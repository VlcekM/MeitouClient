using System.Numerics;
using System.Text.Json;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;
using Meitou.Simulation.Towns;
using Meitou.Tests.Combat;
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
        Tank = "69-t", Mill = "90-t", Bin = "91-t", Tinkering = "71-t";
    /// <summary>
    /// The stat that gives skill factor 1: lerp(0.5, 1.4, x/100) = 1.
    /// </summary>
    const float Unit = 100 / 1.8f;
    const int PlayerFaction = 2;
    static readonly GameConstants Constants = BaseGame with { ProductionSpeed = 2, ResearchRate = 0.3f };
    static readonly Vector3 At = new(1000, 300, 2000);

    /// <summary>
    /// The base game's ARMOUR, CONTAINER and CROSSBOW records (one <c>.TECH.1</c> research each).
    /// </summary>
    const int GearCount = 165;

    /// <summary>
    /// A manual furnace order given at the machine keeps the body until character removal is safe (#2116).
    /// </summary>
    [Fact]
    public void Disposing_of_a_carried_corpse_at_the_furnace_completes_the_order()
    {
        const string furnace = "furnace-t";
        var db = Database();
        var file = new FcsFile();
        file.Records.Add(Function("disposal-t", TownBuildings.CorpseDisposalFunction, 0));
        file.Records.Add(Building(furnace, "Corpse Furnace", "disposal-t"));
        db.Apply(file, "furnace.mod");
        var carry = new Meitou.Simulation.Carrying.CarrySystem(Constants, BodyOptions.Default);
        using var rig = new Rig(db, Constants, [furnace], extra: [carry]);
        rig.Production.Carry = carry;
        var carrier = rig.Add(0, StatsEnumerated.Engineering, Unit);
        var body = rig.Add(0, StatsEnumerated.Engineering, Unit);
        var world = rig.World;
        var table = world.Characters;
        table.Cold(body.Slot)!.Medical!.Kill();
        table.Cold(body.Slot)!.CarriedBy = carrier;
        table.Cold(carrier.Slot)!.Carrying = body;
        world.RunTick();

        world.Commands.Enqueue(new DisposeCorpseOrder([carrier], rig.Sites[0]) { Tick = world.Tick });
        world.RunTicks(60);

        Assert.False(table.IsAlive(body));
        Assert.True(table.Cold(carrier.Slot)!.Carrying.IsNone);
    }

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
            Function("88-t", MachineData.ResourceStorageFunction, 0), TankBuilding()]);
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
    /// A refinery taking crops then water (10 of each, rate 1) and a 4 x 4 resource storage that keeps books, crops and water, its stacks x 10.
    /// </summary>
    static GameDatabase MillDatabase()
    {
        var db = Database();
        var mill = Function("89-t", MachineData.RefineryFunction, 0);
        mill.References["consumes"] = [new FcsReference(Crop, 10, 100, 0), new FcsReference(Water, 10, 100, 0)];
        mill.References["produces"] = [new FcsReference(Gadget, 10, 0, 0)];
        var bin = Building(Bin, "Test Bin", "88-t");
        bin.Bools["has inventory"] = true;
        bin.Ints["storage size width"] = 4;
        bin.Ints["storage size height"] = 4;
        bin.Floats["stackable bonus mult"] = 10;
        bin.References["limit inventory"] = [new FcsReference(Book, 0, 0, 0), new FcsReference(Crop, 0, 0, 0), new FcsReference(Water, 0, 0, 0)];
        var file = new FcsFile();
        file.Records.AddRange([mill, Building(Mill, "Test Mill", "89-t"), bin]);
        db.Apply(file, "mill.mod");
        return db;
    }

    /// <summary>
    /// The record of the installed Wind Generator, by name; null when the data set has none.
    /// </summary>
    static string? WindGeneratorId(GameDatabase db) => db.OfType(FcsRecordType.Building).FirstOrDefault(r => r.Name == "Wind Generator")?.StringId;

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
            PopulationData? population = null, float spacing = 30, ITickSystem[]? extra = null)
        {
            Items = new ItemFactory(db, constants);
            var walk = new OpenGroundWalkability(SyntheticTown.Ground);
            Production = new ProductionSystem(db, constants, BodyOptions.Default, Items, null);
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
            var inventory = new Inventory();
            foreach (var (item, count) in carried) inventory.Add(Items.Create(item, count)!);
            var stats = new CharacterStats();
            stats[stat] = level;
            var cold = new CharacterCold { Name = "worker" + site, Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50),
                    Inventory = inventory, IsPlayer = true, Faction = PlayerFaction };
            var p = World.Buildings.Find(Sites[site])!.Position + new Vector3(0, 0, 10) + offset;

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

    /// <summary>
    /// <c>machines-power</c> prints the grid a complete power machine joins, also one with no town (it was null there).
    /// </summary>
    [Fact]
    public void Machines_power_names_the_grid_of_a_machine_with_no_town()
    {
        using var rig = new Rig(Database(), Constants, [Generator, Lamp]);
        rig.World.RunTick();
        var site = rig.World.Buildings.Find(rig.Sites[1])!;

        using var doc = JsonDocument.Parse(TownReport.MachinesJson(rig.World, null));
        var row = doc.RootElement.GetProperty("machines").EnumerateArray().First(m => m.GetProperty("site").GetString() == rig.Sites[1]);

        Assert.Equal(rig.Production.GridOf(rig.World, site), row.GetProperty("grid").GetInt32());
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

    /// <summary>
    /// A town building an NPC worker of goal 189 stands at is a machine of the town's faction, made when it arrives
    /// (docs/game/buildings-production.md "NPC town machines"): with row 87 first in its plan it operates it and the output grows; with row 92 first
    /// it takes from the output into its inventory what the town wants (<c>Task_EmptyMachine</c> with flag 0, <c>FUN_14033cd10</c>: up to its slot 5
    /// count <c>FUN_140356db0</c>, here the farm's water room) once, and a full output (status 1) goes back to 2.
    /// </summary>
    [Fact]
    public void An_npc_worker_operates_its_town_buildings_machine_and_then_empties_its_output()
    {
        using var rig = new Rig(Database(), Constants, [Farm]);
        const int town = 7;
        var building = new TownBuilding("well", Well, "Well", At, 0, false, false, []);
        var stats = new CharacterStats();
        stats[StatsEnumerated.Labouring] = Unit;
        var squad = new Squad { Id = 1, TemplateId = "t", Faction = town };
        var cold = new CharacterCold { Name = "miner", Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50),
                Inventory = new Inventory(), Faction = town };
        cold.Ai = new Meitou.Simulation.Ai.AiMind { Squad = squad, Behaviour = Meitou.Simulation.Ai.AiBehaviour.Work, WorkOperate = building,
                WorkOwner = town };
        var worker = rig.World.Characters.Spawn(new CharacterHot { Position = At + new Vector3(0, 0, 10), MaxSpeed = 40, WalkSpeed = 15,
                Task = (byte)CharacterTask.Idle }, cold, 0);
        rig.World.RunTicks(600);
        var machine = rig.World.Machines.Find(ProductionSystem.TownWorkId(building));

        Assert.NotNull(machine);
        Assert.True(machine.Output!.Count > 0);

        int made = machine.Output.Count;

        // The farm's water input has room for 2 of the well's 4 or more: the take stops at 2.
        var farmWater = rig.Machine(0).Inputs[0];
        farmWater.Count = farmWater.Recipe.Capacity - 2;
        const int wanted = 2;

        Assert.True(made > wanted);

        machine.Status = 1;
        cold.Ai.WorkOperate = null;
        cold.Ai.CollectFrom = building;
        rig.World.RunTicks(2);

        Assert.Equal(made - wanted, machine.Output.Count);
        Assert.Equal(2, machine.Status);
        Assert.Equal(wanted, cold.Inventory!.All().Where(i => i.Record == Water).Sum(i => i.Quantity));
    }

    /// <summary>
    /// An NPC worker's 92 at a producer whose output nothing in the town wants takes nothing (<c>Task_EmptyMachine</c> with flag 0,
    /// <c>FUN_14033cd10</c>: its slot 5 count <c>FUN_140356db0</c> is 0 with the farm's water input full; cf736b2ac): the output stays, the worker
    /// carries no water, and the task is over (its collect target cleared). Catches the take that emptied the whole output whatever the town
    /// wanted.
    /// </summary>
    [Fact]
    public void An_npc_worker_takes_nothing_from_an_output_nothing_in_the_town_wants()
    {
        using var rig = new Rig(Database(), Constants, [Farm]);
        const int town = 7;
        var building = new TownBuilding("well", Well, "Well", At, 0, false, false, []);
        var stats = new CharacterStats();
        stats[StatsEnumerated.Labouring] = Unit;
        var squad = new Squad { Id = 1, TemplateId = "t", Faction = town };
        var cold = new CharacterCold { Name = "miner", Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50),
                Inventory = new Inventory(), Faction = town };
        cold.Ai = new Meitou.Simulation.Ai.AiMind { Squad = squad, Behaviour = Meitou.Simulation.Ai.AiBehaviour.Work, WorkOperate = building,
                WorkOwner = town };
        rig.World.Characters.Spawn(new CharacterHot { Position = At + new Vector3(0, 0, 10), MaxSpeed = 40, WalkSpeed = 15,
                Task = (byte)CharacterTask.Idle }, cold, 0);
        rig.World.RunTicks(600);
        var machine = rig.World.Machines.Find(ProductionSystem.TownWorkId(building))!;
        int made = machine.Output!.Count;

        Assert.True(made > 0);

        var farmWater = rig.Machine(0).Inputs[0];
        farmWater.Count = farmWater.Recipe.Capacity;
        machine.Status = 1;
        cold.Ai.WorkOperate = null;
        cold.Ai.CollectFrom = building;
        rig.World.RunTicks(2);

        Assert.Null(cold.Ai.CollectFrom);
        Assert.Equal(made, machine.Output.Count);
        Assert.Equal(0, cold.Inventory!.All().Where(i => i.Record == Water).Sum(i => i.Quantity));
    }

    /// <summary>
    /// The fill fetch (row 94's finder <c>FUN_14059d9b0</c>, 6f851ab42; docs/game/buildings-production.md "NPC town machines"): for a mill with
    /// crops in its first input and its second empty, the finder walks the empty input first, so it fetches water. At the storage, which lists
    /// books, crops and water in that order, the take (<c>Task_EmptyMachine</c> flag 0, <c>FUN_140356db0</c>) is the first record the town wants:
    /// the crops the mill's first input has room for (7), not the water looked for and not the books nobody wants. Catches the finder that took the
    /// inputs in list order and the take bounded to the looked-for record.
    /// </summary>
    [Fact]
    public void A_fill_fetch_walks_the_empty_input_first_and_takes_the_storages_first_wanted_record()
    {
        using var rig = new Rig(MillDatabase(), Constants, [Mill, Bin]);
        var worker = rig.Add(0, StatsEnumerated.Labouring, Unit);
        rig.World.RunTick();
        var (mill, bin) = (rig.Machine(0), rig.Machine(1).Storage!);
        mill.Inputs[0].Count = 3;
        foreach (string item in new[] { Book, Crop, Water }) Assert.True(bin.Add(rig.Items.Create(item, 20)!));
        var cold = rig.World.Characters.Cold(worker.Slot)!;
        var at = rig.World.Characters.Next[worker.Slot].Position;

        Assert.Equal([Book, Crop, Water], bin.Items.Select(i => i.Record).Distinct());

        var source = FillSources.Find(rig.World, null, mill, cold, at, []);

        Assert.Equal((FillSourceKind.Storage, Water, rig.Sites[1]), (source?.Kind, source?.Record, source?.Store));

        int taken = FillDemand.TakeStored(rig.World, null, cold, at, bin, rig.Sites[1], Bin, cold.Inventory!);

        Assert.Equal(7, taken);
        Assert.Equal((0, 7, 0), (rig.Count(worker, Book), rig.Count(worker, Crop), rig.Count(worker, Water)));
    }

    // ------------------------------------------------------------------ items and research costs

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
    /// A rock (an <c>is foliage</c> iron mine) belongs to no faction until a player character starts working it, then to the player's faction
    /// (Task_OperateMachine slot 1, docs/game/ui-screens.md "Selected building", Rocks).
    /// </summary>
    [Fact]
    public void A_rock_becomes_the_players_once_a_player_character_works_it()
    {
        var db = Database();
        var rockFn = Rec("89-t", FcsRecordType.BuildingFunctionality, "Rock Mine");
        rockFn.Ints["function"] = MachineData.MineFunction;
        rockFn.Ints["world resource mining"] = ResourceField.IronResource;
        rockFn.References["produces"] = [new FcsReference(Crop, 10, 0, 0)];
        var rockRecord = Rec("90-t", FcsRecordType.Building, "Test Rock");
        rockRecord.Bools["is foliage"] = true;
        rockRecord.References["functionality"] = [new FcsReference("89-t", 0, 0, 0)];
        var file = new FcsFile();
        file.Records.AddRange([rockFn, rockRecord]);
        db.Apply(file, "rock.mod");
        using var rig = new Rig(db, Constants, [Well]);
        string rock = ProductionSystem.NaturalId("90-t", At + new Vector3(0, 0, 20));

        Assert.Equal(-1, rig.Production.RichnessOf(rig.World, rock)!.Value.Owner);

        var worker = rig.Add(0, StatsEnumerated.Labouring, Unit);
        rig.World.Commands.Enqueue(new OperateOrder([worker], rock) { Tick = rig.World.Tick });
        for (int t = 0; t < 300 && rig.World.Characters.Cold(worker.Slot)!.Operating == false; t++) rig.World.RunTick();

        Assert.Equal(PlayerFaction, rig.Production.RichnessOf(rig.World, rock)!.Value.Owner);
    }

    // ------------------------------------------------------------------ crafting

    /// <summary>
    /// A paused drag moves the job with its stored work and binds the new front's ingredient. A drop from an obsolete queue does nothing (#2117).
    /// </summary>
    [Fact]
    public void Moving_a_paused_crafting_queue_preserves_jobs_and_rebinds_the_front()
    {
        using var rig = new Rig(Database(), Constants, [Workshop], snapshots: true);
        var world = rig.World;
        world.RunTick();
        var machine = rig.Machine(0);
        var craft = machine.Craft!;
        string site = rig.Sites[0];
        long tick = world.Tick;
        world.Commands.Enqueue(new QueueCraft(site, Gadget, 2) { Tick = tick });
        world.ApplyPausedInterfaceCommands();
        var first = craft.Queue[0];
        var second = craft.Queue[1];
        var last = new CraftJob(first.Recipe with { Option = first.Option with { Item = Book }, Inputs = [new(Water, 1)] })
            { Progress = 0.4f, Critical = 1 };
        craft.Queue.Add(last);
        string[] original = [Gadget, Gadget, Book];

        world.Commands.Enqueue(new MoveCraft(site, 2, 0, original) { Tick = tick });
        world.ApplyPausedInterfaceCommands();

        Assert.Equal(tick, world.Tick);
        Assert.Equal([last, first, second], craft.Queue);
        Assert.Equal((0.4f, 1), (last.Progress, (int)last.Critical));
        Assert.Equal((Book, Water), (craft.Bound, machine.Inputs[0].Item));
        Assert.Equal([Book, Gadget, Gadget], world.Snapshot.Machines.Single(m => m.Site == site).Craft!.Queue.Select(j => j.Key));

        world.Commands.Enqueue(new MoveCraft(site, 0, 2, original) { Tick = tick });
        world.ApplyPausedInterfaceCommands();
        Assert.Same(last, craft.Queue[0]);

        world.Commands.Enqueue(new MoveCraft(site, 0, 2, [Book, Gadget, Gadget]) { Tick = tick });
        world.ApplyPausedInterfaceCommands();
        Assert.Equal([first, second, last], craft.Queue);
        Assert.Equal((Gadget, Crop), (craft.Bound, machine.Inputs[0].Item));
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
    [InlineData(0, 2, 0, false)]
    [InlineData(0, 2, -1, false)]
    [InlineData(0, 2, 4, false)]
    [InlineData(1, 0, 2, false)]
    [InlineData(0, 1, 2, false)]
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

    /// <summary>
    /// A repeated identical recipe can replace the front job without changing the recipe sequence; a drag from before that completion is stale.
    /// </summary>
    [Fact]
    public void A_crafting_drag_is_rejected_when_identical_repeated_jobs_have_changed()
    {
        using var rig = new Rig(Database(), Constants, [Workshop], snapshots: true);
        var worker = rig.Add(0, StatsEnumerated.Engineering, Unit, (Crop, 5));
        var world = rig.World;
        world.RunTick();
        string site = rig.Sites[0];
        world.Commands.Enqueue(new QueueCraft(site, Gadget, 3) { Tick = world.Tick });
        world.Commands.Enqueue(new RepeatCrafts(site, true) { Tick = world.Tick });
        world.RunTick();
        rig.Put(worker, Crop, 0, 0);
        world.Commands.Enqueue(new OperateOrder([worker], site) { Tick = world.Tick });
        var craft = rig.Machine(0).Craft!;
        var finished = craft.Queue[0];
        var pressed = world.Snapshot.Machines.Single(m => m.Site == site).Craft!;
        string[] expected = [.. pressed.Queue.Select(j => j.Key)];

        for (int i = 0; i < 4000 && craft.Queue.Contains(finished); i++) world.RunTick();

        Assert.DoesNotContain(finished, craft.Queue);
        Assert.Equal(expected, craft.Queue.Select(j => j.Option.Key));
        var afterCompletion = craft.Queue.ToArray();
        world.Commands.Enqueue(new MoveCraft(site, 2, 0, expected) { Tick = world.Tick, ExpectedRevision = pressed.QueueRevision });
        world.ApplyPausedInterfaceCommands();

        Assert.Equal(afterCompletion, craft.Queue);
        var current = world.Snapshot.Machines.Single(m => m.Site == site).Craft!;
        Assert.NotEqual(pressed.QueueRevision, current.QueueRevision);
        world.Commands.Enqueue(new MoveCraft(site, 2, 0, expected) { Tick = world.Tick, ExpectedRevision = current.QueueRevision });
        world.ApplyPausedInterfaceCommands();
        Assert.Equal([afterCompletion[2], afterCompletion[0], afterCompletion[1]], craft.Queue);
        Assert.NotEqual(current.QueueRevision, world.Snapshot.Machines.Single(m => m.Site == site).Craft!.QueueRevision);
    }

    /// <summary>
    /// A crafting bench with output per day set still works in recipe hours (#1829). At output rate 0.2 and production mult 48 the operator
    /// consumes a crop and finishes the gadget within its normal craft time.
    /// </summary>
    [Fact]
    public void A_crafting_bench_with_output_per_day_uses_the_recipe_time()
    {
        var db = Database();
        var function = WorkshopFunction();
        function.Bools["output per day"] = true;
        function.Floats["production mult"] = 48;
        var workshop = Building(Workshop, "Test Workshop", function.StringId);
        workshop.Floats["output rate"] = 0.2f;
        var file = new FcsFile();
        file.Records.AddRange([function, workshop]);
        db.Apply(file, "workshop.mod");

        using var rig = new Rig(db, Constants, [Workshop]);
        var worker = rig.Add(0, StatsEnumerated.Engineering, Unit, (Crop, 1));
        rig.World.RunTick();
        string site = rig.Sites[0];
        rig.World.Commands.Enqueue(new QueueCraft(site, Gadget) { Tick = rig.World.Tick });
        rig.World.RunTick();
        rig.Put(worker, Crop, 0, 0);
        rig.World.Commands.Enqueue(new OperateOrder([worker], site) { Tick = rig.World.Tick });
        rig.World.RunTicks(300);

        var machine = rig.Machine(0);
        Assert.Equal(Gadget, Assert.Single(machine.Craft!.Done).Record);
        Assert.Empty(machine.Craft.Queue);
        Assert.Equal(0, machine.Inputs[0].Count);
    }

    /// <summary>
    /// A weapon type learned through research can be listed and queued even when the player's manufacturer omits it (#2112).
    /// </summary>
    [Fact]
    public void The_smith_can_queue_a_researched_weapon_outside_the_manufacturers_list()
    {
        var db = Database();
        var weapon = Rec("training-sword", FcsRecordType.Weapon, "Training Sword");
        var model = Rec("smith-model", FcsRecordType.MaterialSpecsWeapon, "Smith Model");
        var maker = Rec(CraftBench.PlayerWeapons, FcsRecordType.WeaponManufacturer, "Homemade");
        maker.References["weapon models"] = [new FcsReference(model.StringId, 5, 0, 0)];
        var function = WorkshopFunction();
        function.References["weapon crafts"] = [new FcsReference(model.StringId, 0, 0, 0)];
        var smithing = Rec("smithing", FcsRecordType.Research, "Smithing");
        smithing.References["enable weapon model"] = [new FcsReference(model.StringId, 0, 0, 0)];
        var training = Rec("training", FcsRecordType.Research, "Training");
        training.References["enable weapon type"] = [new FcsReference(weapon.StringId, 0, 0, 0)];
        var file = new FcsFile();
        file.Records.AddRange([weapon, model, maker, function, smithing, training]);
        db.Apply(file, "training.mod");

        using var rig = new Rig(db, Constants, [Workshop], snapshots: true);
        string site = rig.Sites[0];
        string key = weapon.StringId + "|" + model.StringId;
        rig.World.Research.Set(db, [smithing.StringId]);
        rig.World.RunTick();
        rig.World.Commands.Enqueue(new QueueCraft(site, key) { Tick = rig.World.Tick });
        rig.World.RunTick();
        Assert.DoesNotContain(rig.World.Snapshot.Crafts[site], o => o.Key == key && o.Listed);
        Assert.Empty(rig.Machine(0).Craft!.Queue);

        rig.World.Research.Set(db, [smithing.StringId, training.StringId]);
        rig.World.RunTick();
        Assert.Single(rig.World.Snapshot.Crafts[site], o => o.Key == key && o.Listed && o.Unlocked);
        rig.World.Commands.Enqueue(new QueueCraft(site, key) { Tick = rig.World.Tick });
        rig.World.RunTick();
        Assert.Equal(key, Assert.Single(rig.Machine(0).Craft!.Queue).Option.Key);
    }

    /// <summary>
    /// The Craft window's ITEMS list gains the workshop's gadget when its research is learned (#1828).
    /// </summary>
    [Fact]
    public void A_workshop_lists_its_recipe_only_after_its_research_is_learned()
    {
        var db = Database();
        using var rig = new Rig(db, Constants, [Workshop], snapshots: true);
        string site = rig.Sites[0];
        rig.World.Research.Set(db, []);
        rig.World.RunTick();

        Assert.DoesNotContain(rig.World.Snapshot.Crafts[site], o => o.Key == Gadget && o.Listed);

        rig.World.Research.Set(db, [Tinkering]);
        rig.World.RunTick();

        var recipe = Assert.Single(rig.World.Snapshot.Crafts[site], o => o.Listed);
        Assert.Equal(Gadget, recipe.Key);
        Assert.True(recipe.Unlocked);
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
    /// A machine without a town joins the grid of the nearest town (any owner, no distance cap) and needs a generator there: no free power.
    /// </summary>
    [Fact]
    public void A_no_town_machine_without_a_generator_has_no_power()
    {
        using var rig = new Rig(Database(), Constants, [Lamp], town: 0);
        rig.World.Buildings.AddTown(At + new Vector3(100, 0, 0), PlayerFaction);
        rig.World.RunTicks(2);
        Assert.False(rig.Machine(0).HasPower);
    }

    /// <summary>
    /// A generator of the nearest town powers a machine without a town; one of a farther town does not.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_no_town_machine_is_powered_by_the_nearest_towns_generator_only(bool generatorInNearestTown)
    {
        using var rig = new Rig(Database(), Constants, [Generator, Lamp], town: 0);
        var near = rig.World.Buildings.AddTown(At + new Vector3(100, 0, 0), PlayerFaction);
        var far = rig.World.Buildings.AddTown(At + new Vector3(9000, 0, 0), PlayerFaction);
        rig.World.Buildings.Find(rig.Sites[0])!.Town = generatorInNearestTown ? near.Number : far.Number;
        rig.World.RunTick();
        var generator = rig.Production.Ensure(rig.World, rig.World.Buildings.Find(rig.Sites[0])!)!;
        generator.Inputs[0].Count = 10;
        rig.World.RunTicks(2);
        Assert.Equal(generatorInNearestTown, rig.Machine(1).Granted > 0);
        Assert.Equal(generatorInNearestTown, rig.Machine(1).HasPower);
    }

    /// <summary>
    /// A generator whose saved town is NO_TOWN joins no frame (the original: NO_TOWN is no frame; Goonrock's Wind Generator II 1099 outside the
    /// radius), so it powers nothing, while the same generator with no handle at all joins the nearest town's grid.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_generator_in_no_town_powers_no_grid(bool inNoTown)
    {
        using var rig = new Rig(Database(), Constants, [Generator, Lamp], town: 0);
        rig.World.Buildings.AddTown(At + new Vector3(100, 0, 0), PlayerFaction);
        var site = rig.World.Buildings.Find(rig.Sites[0])!;
        if (inNoTown) (site.ForeignTown, site.InNoTown) = (new Data.Save.Hand((int)FcsRecordType.Town, 511, -3, 0, 0), true);
        rig.World.RunTick();
        rig.Production.Ensure(rig.World, site)!.Inputs[0].Count = 10;
        rig.World.RunTicks(2);

        Assert.Equal(!inNoTown, rig.Machine(1).HasPower);
    }

    /// <summary>
    /// Operating a machine without a town needs power from the grid of the nearest town as well (the order check reads the same grid as the
    /// machine's power): with no generator there the order is refused, with a fuelled one it runs.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Operating_a_no_town_machine_needs_power_from_the_nearest_towns_grid(bool generatorInNearestTown)
    {
        using var rig = new Rig(Database(), Constants, [Generator, PoweredWorkshop], town: 0);
        var worker = rig.Add(1, StatsEnumerated.Engineering, Unit);
        var town = rig.World.Buildings.AddTown(At + new Vector3(100, 0, 0), PlayerFaction);
        rig.World.RunTick();

        // A fed workshop: an empty input refuses the order before its power is asked (row 87's !62 precedes 93).
        rig.Production.Ensure(rig.World, rig.World.Buildings.Find(rig.Sites[1])!)!.Inputs[0].Count = 10;
        if (generatorInNearestTown)
        {
            rig.World.Buildings.Find(rig.Sites[0])!.Town = town.Number;
            rig.Production.Ensure(rig.World, rig.World.Buildings.Find(rig.Sites[0])!)!.Inputs[0].Count = 10;
        }

        rig.World.RunTicks(6);

        Assert.Equal(generatorInNearestTown, rig.World.CanOrder(Data.Gameplay.Ai.TaskType.OperateMachinery, worker, site: rig.Sites[1]).Can);
    }

    /// <summary>
    /// A machine without a town in a world with no town at all is never registered: even beside a fuelled generator a machine that draws power gets
    /// none, while one that draws nothing keeps full satisfaction.
    /// </summary>
    [Fact]
    public void A_no_town_machine_in_a_world_without_towns_gets_no_power()
    {
        using var rig = new Rig(Database(), Constants, [Generator, Lamp, Bench], town: 0);
        rig.World.RunTick();
        rig.Production.Ensure(rig.World, rig.World.Buildings.Find(rig.Sites[0])!)!.Inputs[0].Count = 10;
        rig.World.RunTicks(2);
        Assert.Equal(0, rig.Machine(1).Power);
        Assert.Equal(1, rig.Machine(2).Power);
    }

    /// <summary>
    /// A machine without a town joins the frame of the nearest town of the level data when that is nearer than any player town (a bought house in
    /// an NPC town): a generator beside that town powers it, one beside a far player town does not feed it; with no generator in that town's grid
    /// the machine gets no power (the NPC town's frame has only the generation placed in it, and a player machine needs some).
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_no_town_machine_joins_a_nearer_npc_towns_grid(bool generatorBesideNpcTown)
    {
        var db = Database();
        var file = new FcsFile();
        var town = Rec("30-t", FcsRecordType.Town, "Npc Town");
        town.Ints["type"] = (int)TownType.Town;
        file.Records.Add(town);
        db.Apply(file, "town.mod");
        float spacing = generatorBesideNpcTown ? 30 : 20000;
        var population = PopulationData.Create(db, [new TownPlacement("npc", "30-t", At + new Vector3(spacing, 0, 0), null)]);
        using var rig = new Rig(db, Constants, [Generator, Lamp], town: 0, population: population, spacing: spacing);
        rig.World.Buildings.AddTown(At + new Vector3(generatorBesideNpcTown ? 90000 : 0, 0, 0), PlayerFaction);
        rig.World.RunTick();
        rig.Production.Ensure(rig.World, rig.World.Buildings.Find(rig.Sites[0])!)!.Inputs[0].Count = 10;
        rig.World.RunTicks(6);   // the frames run one town per tick

        Assert.Equal(generatorBesideNpcTown, rig.Machine(1).Granted > 0);
        Assert.Equal(generatorBesideNpcTown, rig.Machine(1).HasPower);
        Assert.Equal(generatorBesideNpcTown ? 1 : 0, rig.Machine(1).Power);
    }

    /// <summary>
    /// A generator's saved switch and construction progress, independently of its broken flag and fuel level.
    /// </summary>
    static FcsRecord GeneratorState(bool on = true, float progress = float.PositiveInfinity, bool broken = false)
    {
        var state = Rec("npc-state", FcsRecordType.GamestateBuilding, "Generator state");
        state.Bools["power on"] = on;
        state.Bools["broken"] = broken;
        state.Bools["is complete"] = float.IsPositiveInfinity(progress);
        state.Floats["construction progress"] = progress;
        state.Floats["consumption amount-0"] = 0;
        return state;
    }

    /// <summary>
    /// An NPC generator rated 20 with a construction target of 20, and a player consumer drawing 20. A synthetic wind rotor needs no install.
    /// </summary>
    static Rig NpcGeneratorRig(FcsRecord? level = null, FcsRecord? saved = null, bool wind = false, bool rotor = true,
        bool freshZone = false, bool playerOwned = false)
    {
        var db = Database();
        var generator = Powered(Building("npc-generator", "NPC Generator", wind ? "npc-wind" : "85-t"), 20);
        generator.Ints["build materials"] = 20;
        if (wind && rotor) generator.References["parts"] = [new("npc-rotor", 0, 0, 0)];

        var part = Rec("npc-rotor", FcsRecordType.BuildingPart, "Wind rotor");
        part.Filenames["phs or mesh"] = "rotor.mesh";
        part.Ints["rotation function"] = RotorSpec.WindSpeed;
        part.Floats["wind speed rotation min"] = 10;
        part.Floats["wind speed rotation max"] = 30;
        var file = new FcsFile();
        file.Records.AddRange([generator, part, Function("npc-wind", MachineData.GeneratorFunction, 0), Function("npc-load", 12, 0),
            Powered(Building("npc-consumer", "Power consumer", "npc-load"), -20)]);
        if (level is not null) file.Records.Add(level);
        db.Apply(file, "npc.mod");
        Assert.Equal(wind, MachineData.From(db, db.Find("npc-generator")!)!.IsWind);

        var at = At + new Vector3(30, 0, 0);
        var zone = new ZoneCoordinate(32, 32);
        var building = new TownBuilding("gen", "npc-generator", "Generator", at, 0, false, false, [])
        {
            Zone = zone,
            LevelState = level is null ? null : db.Find(level.StringId),
            OwnerFactionId = playerOwned ? FactionData.PlayerId : null,
        };
        var site = new TownSite(0, new TownData { Id = "npc", Name = "Npc Town", Type = TownType.Town }, at, zone) { Buildings = [building] };
        var population = new PopulationData
        {
            Db = db, Sites = [site], PlayerFaction = PlayerFaction,
            Factions = [new FactionData { Id = "npc", Name = "NPC" }, new FactionData { Id = "other", Name = "Other" },
                new FactionData { Id = FactionData.PlayerId, Name = "Player" }],
        };
        var rig = new Rig(db, Constants, ["npc-consumer"], town: 0, population: population);
        if (!freshZone) rig.World.SavedZones.Add(zone);
        if (saved is not null) rig.World.Fixtures.Saved = new Dictionary<string, FcsRecord> { [building.Key] = saved };
        rig.World.Weather = new Wind(30);
        return rig;
    }

    /// <summary>
    /// NPC output ignores empty fuel inputs and daylight; any stored fuel is not required to sustain the grid.
    /// </summary>
    [Theory]
    [InlineData(0f, false)]
    [InlineData(0f, true)]
    [InlineData(1f, false)]
    [InlineData(1f, true)]
    public void An_npc_fuel_generator_supplies_power_without_fuel(float fuel, bool daytime)
    {
        var state = GeneratorState();
        state.Floats["consumption amount-0"] = fuel;
        using var rig = NpcGeneratorRig(state);
        rig.World.Daytime = daytime;
        rig.World.RunTicks(120);

        Assert.Equal((20f, 1f, true), (rig.Machine(0).Granted, rig.Machine(0).Power, rig.Machine(0).HasPower));
    }

    /// <summary>
    /// A fresh zone ignores the NPC level switch, while a saved zone or player-owned generator reads the state's missing switch as false.
    /// </summary>
    [Theory]
    [InlineData(false, false, false, 20f)]
    [InlineData(true, false, false, 0f)]
    [InlineData(true, true, false, 20f)]
    [InlineData(true, true, true, 0f)]
    public void An_npc_generator_uses_the_power_default_of_its_state(bool hasState, bool freshZone, bool playerOwned, float expected)
    {
        var state = GeneratorState();
        state.Bools.Remove("power on");
        using var rig = NpcGeneratorRig(hasState ? state : null, wind: true, freshZone: freshZone, playerOwned: playerOwned);
        rig.World.RunTicks(6);

        Assert.Equal(expected, rig.Machine(0).Granted);
    }

    /// <summary>
    /// A fresh NPC building is complete even when level progress is absent, zero or partial; saved-zone and player construction use the stored value.
    /// </summary>
    [Theory]
    [InlineData(true, false, false, 0f, 20f)]
    [InlineData(true, false, true, 0f, 20f)]
    [InlineData(true, false, true, 5f, 20f)]
    [InlineData(false, false, false, 0f, 0f)]
    [InlineData(true, true, true, 5f, 5f)]
    public void A_fresh_npc_generator_defaults_to_complete_construction(bool freshZone, bool playerOwned, bool hasProgress,
        float progress, float expected)
    {
        var state = GeneratorState(progress: progress);
        if (!hasProgress) state.Floats.Remove("construction progress");
        using var rig = NpcGeneratorRig(state, wind: true, freshZone: freshZone, playerOwned: playerOwned);
        rig.World.RunTicks(6);

        Assert.Equal(expected, rig.Machine(0).Granted);
    }

    /// <summary>
    /// Both fuel and wind generators obey the level switch, and the saved whole state replaces it in either direction.
    /// </summary>
    [Theory]
    [InlineData(false, false, false, 0f)]
    [InlineData(true, false, false, 0f)]
    [InlineData(false, false, true, 20f)]
    [InlineData(true, false, true, 20f)]
    [InlineData(false, true, false, 0f)]
    [InlineData(true, true, false, 0f)]
    public void An_npc_generator_reads_its_level_switch_then_its_saved_switch(bool wind, bool levelOn, bool savedOn, float expected)
    {
        using var rig = NpcGeneratorRig(GeneratorState(levelOn), wind: wind);
        rig.World.RunTicks(6);
        Assert.Equal(levelOn ? 20f : 0f, rig.Machine(0).Granted);

        rig.World.Fixtures.Saved = new Dictionary<string, FcsRecord> { [BuildingKey.Of(new(32, 32), "gen")] = GeneratorState(savedOn) };
        rig.World.RunTicks(6);
        Assert.Equal(expected, rig.Machine(0).Granted);
    }

    /// <summary>
    /// Construction progress scales NPC output; broken does not independently cut it, and a saved state's missing keys do not inherit level keys.
    /// </summary>
    [Theory]
    [InlineData(0f, true, false, 0f)]
    [InlineData(5f, true, false, 5f)]
    [InlineData(5f, true, true, 5f)]
    [InlineData(float.PositiveInfinity, true, true, 20f)]
    [InlineData(5f, false, false, 0f)]
    public void An_npc_generator_uses_saved_construction_health(float progress, bool hasProgress, bool broken, float expected)
    {
        var saved = GeneratorState(progress: progress, broken: broken);
        if (!hasProgress) saved.Floats.Remove("construction progress");
        using var rig = NpcGeneratorRig(GeneratorState(), saved);
        rig.World.RunTicks(6);

        Assert.Equal(expected, rig.Machine(0).Granted);
    }

    /// <summary>
    /// Wind uses the placed rotor's range, gives nothing below one unit and still scales by construction health.
    /// </summary>
    [Theory]
    [InlineData(0f, true, 20f, 0f)]
    [InlineData(10f, true, 20f, 0f)]
    [InlineData(10.5f, true, 20f, 0f)]
    [InlineData(11f, true, 20f, 1f)]
    [InlineData(20f, true, 20f, 10f)]
    [InlineData(50f, true, 20f, 20f)]
    [InlineData(50f, false, 20f, 0f)]
    [InlineData(20f, true, 10f, 5f)]
    public void An_npc_wind_generator_needs_its_rotor_wind_and_health(float wind, bool rotor, float progress, float expected)
    {
        using var rig = NpcGeneratorRig(GeneratorState(progress: progress), wind: true, rotor: rotor);
        rig.World.Weather = new Wind(wind);
        rig.World.RunTicks(6);

        Assert.Equal(expected, rig.Machine(0).Granted, 0.0001f);
    }

    /// <summary>
    /// A complete player research bench with an unresolved town contributes its level.
    /// </summary>
    [Fact]
    public void A_no_town_research_bench_raises_the_global_bench_level()
    {
        using var rig = new Rig(Database(), Constants, [Bench], town: 0);
        rig.World.RunTick();
        Assert.Equal(1, rig.World.Research.BenchLevel);
    }

    /// <summary>
    /// Furniture in a bought NPC-town house has no player outpost number but still unlocks and advances research.
    /// </summary>
    [Fact]
    public void A_bought_house_bench_unlocks_and_advances_research()
    {
        using var rig = new Rig(Database(), Constants, [Bench], town: 0);
        var worker = rig.Add(0, StatsEnumerated.Science, Unit, (Book, 2));
        rig.World.RunTick();
        Assert.Equal(1, rig.World.Research.BenchLevel);

        rig.Put(worker, Book, 0, -1);
        rig.World.RunTick();
        rig.World.Commands.Enqueue(new QueueResearch(Study) { Tick = rig.World.Tick });
        rig.World.RunTick();
        Assert.Single(rig.World.Research.Queue);

        rig.World.Commands.Enqueue(new OperateOrder([worker], rig.Sites[0]) { Tick = rig.World.Tick });
        rig.World.RunTicks(120);
        Assert.True(rig.World.Research.Queue[0].Seconds > 0);
    }

    /// <summary>
    /// An operated player bench with an unresolved town advances queued research.
    /// </summary>
    [Fact]
    public void An_unresolved_bench_advances_queued_research()
    {
        using var rig = new Rig(Database(), Constants, [Bench], town: 0);
        var worker = rig.Add(0, StatsEnumerated.Science, Unit);
        rig.World.Research.Enqueue(Study);
        rig.World.Commands.Enqueue(new OperateOrder([worker], rig.Sites[0]) { Tick = rig.World.Tick });
        rig.World.RunTicks(120);

        Assert.True(rig.World.Research.Queue[0].Seconds > 0);
        Assert.True(rig.World.Research.Rate > 0);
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
    /// The installed Weapon Smith (2033) and Leather Armour Crafting Bench (2262) offer the documented crafts (docs/game/buildings-production.md
    /// "Crafting"): every PLAYER_WEAPONS weapon type in each listed model, a katana at level 30 taking (0.3² x 100 x value/300 x 2/P) h and its
    /// material cost in iron plates; a Tricorn Hat taking coverage/100 x lerp(0.4, 1, 5) x 0.6 h and drawing coverage/100 leather and that x fabrics
    /// amount of fabrics. With no research the weapons are locked; with all of it some are not.
    /// </summary>
    // ------------------------------------------------------------------ hauling

    #region Haulage and job lists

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
    /// A storage for one kind of gear (ARMOUR <c>itemtype limit</c>, no list) on a "Hauling to" job takes in loose armour whatever section it
    /// keeps: one spawned on the ground (no section) and one taken off a body (its equipment section), but not one another faction owns
    /// (docs/simulation.md "Production", job 124). Catches the loose pass asking an inventory item's section of a ground item, which left spawned
    /// and stripped gear lying.
    /// </summary>
    [Fact]
    public void A_gear_storage_hauls_loose_gear_of_any_section_but_not_another_factions()
    {
        var db = Database();
        var file = new FcsFile();
        foreach (var (id, name) in new[] { ("900-t", "Spawned Shirt"), ("901-t", "Stripped Shirt"), ("902-t", "Owned Shirt") })
        {
            var armour = Rec(id, FcsRecordType.Armour, name);
            armour.Floats["weight kg"] = 1;
            file.Records.Add(armour);
        }

        var box = Building("903-t", "Armour Box", "88-t");
        box.Bools["has inventory"] = true;
        box.Ints["storage size width"] = 8;
        box.Ints["storage size height"] = 8;
        box.Ints["itemtype limit"] = (int)FcsRecordType.Armour;
        file.Records.Add(box);
        db.Apply(file, "gear.mod");
        using var rig = new Rig(db, Constants, ["903-t"]);
        var hauler = rig.Add(0, StatsEnumerated.Labouring, Unit);
        rig.World.RunTick();

        var at = rig.World.Buildings.Find(rig.Sites[0])!.Position;
        void Lay(string record, string section, float dx, int owner)
        {
            var item = rig.Items.Create(record, 1)!;
            item.Section = section;
            rig.World.GroundItems.Place(item, at + new Vector3(dx, 0, 40), 0, null, owner);
        }

        Lay("900-t", "", 60, -1);
        Lay("901-t", "armour", -60, -1);
        Lay("902-t", "main", 90, rig.World.Player.Faction + 7);
        rig.World.Commands.Enqueue(new AddJob([hauler], Data.Gameplay.Ai.TaskType.OperateStorage, rig.Sites[0]) { Tick = rig.World.Tick });
        int Stored(string r) => rig.Machine(0).Storage!.Items.Where(i => i.Record == r).Sum(i => i.Quantity);
        for (int t = 0; t < 30000 && Stored("900-t") + Stored("901-t") < 2; t++) rig.World.RunTick();
        for (int t = 0; t < 3000; t++) rig.World.RunTick();

        Assert.Equal((1, 1, 0), (Stored("900-t"), Stored("901-t"), Stored("902-t")));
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

    /// <summary>
    /// <see cref="SimWorld.StorageRank(CharacterId, string, StorageUse, string?)"/> (docs/modding.md "Storage priority"): a filter's refusal is
    /// Forbidden, any system's Forbidden wins, else the first answer other than Normal in system order, so take and put rank apart (an overstock
    /// store: put low, take critical); a system that throws answers Normal. Catches a priority that ignored the filters, let a later system's
    /// Forbidden be overruled or let a throwing system break the search.
    /// </summary>
    [Fact]
    public void A_storage_rank_combines_filters_and_priority_systems()
    {
        StoragePriority First(string s, StorageUse use) => s switch
        {
            "over" => use == StorageUse.Put ? StoragePriority.Low : StoragePriority.Critical,
            "boom" => throw new InvalidOperationException("test"),
            _ => StoragePriority.Normal,
        };
        StoragePriority Second(string s, StorageUse use) => s is "over" or "pref" ? StoragePriority.Preferred
            : s == "shut" ? StoragePriority.Forbidden
            : StoragePriority.Normal;
        using var rig = new Rig(Database(), Constants, [Tank], extra: [new Refuses("refused"), new Ranks(First), new Ranks(Second)]);
        var who = rig.Add(0, StatsEnumerated.Labouring, Unit);
        rig.World.RunTick();
        StoragePriority Rank(string s, StorageUse use) => rig.World.StorageRank(who, s, use, Water);

        Assert.Equal(StoragePriority.Forbidden, Rank("refused", StorageUse.Take));
        Assert.Equal((StoragePriority.Low, StoragePriority.Critical), (Rank("over", StorageUse.Put), Rank("over", StorageUse.Take)));
        Assert.Equal(StoragePriority.Preferred, Rank("pref", StorageUse.Put));
        Assert.Equal(StoragePriority.Forbidden, Rank("shut", StorageUse.Put));
        Assert.Equal(StoragePriority.Normal, Rank("boom", StorageUse.Take));
        Assert.Equal(StoragePriority.Normal, Rank("plain", StorageUse.Take));
    }

    /// <summary>
    /// The town fill fetch (<see cref="FillSources"/>) takes from the storage of the highest take priority, the nearest among equals: without a
    /// priority system the nearer bin, with the farther bin ranked Critical for taking (the nearer Low) the farther one, and with the nearer one
    /// Forbidden the farther one. Catches a finder that kept nearest-first or asked the priority only for nearer storages.
    /// </summary>
    [Theory]
    [InlineData(StoragePriority.Normal, StoragePriority.Normal, 1)]
    [InlineData(StoragePriority.Low, StoragePriority.Critical, 2)]
    [InlineData(StoragePriority.Forbidden, StoragePriority.Normal, 2)]
    [InlineData(StoragePriority.Preferred, StoragePriority.Preferred, 1)]
    public void A_fill_fetch_takes_from_the_storage_of_the_highest_take_priority(StoragePriority near, StoragePriority far, int expected)
    {
        Rig? built = null;
        StoragePriority Rank(string s, StorageUse use) => use != StorageUse.Take ? StoragePriority.Normal
            : s == built!.Sites[1] ? near
            : s == built.Sites[2] ? far
            : StoragePriority.Normal;
        using var rig = built = new Rig(MillDatabase(), Constants, [Mill, Bin, Bin], extra: [new Ranks(Rank)]);
        var worker = rig.Add(0, StatsEnumerated.Labouring, Unit);
        rig.World.RunTick();
        rig.Machine(0).Inputs[0].Count = 3;
        foreach (int bin in new[] { 1, 2 }) Assert.True(rig.Machine(bin).Storage!.Add(rig.Items.Create(Water, 20)!));
        var cold = rig.World.Characters.Cold(worker.Slot)!;
        var at = rig.World.Characters.Next[worker.Slot].Position;

        var source = FillSources.Find(rig.World, null, rig.Machine(0), cold, at, []);

        Assert.Equal(rig.Sites[expected], source?.Store);
    }

    /// <summary>
    /// An operator hauls a full well's water to the storage of the highest put priority, the nearest among equals: without a priority system the
    /// nearer tank, with the farther tank Preferred for putting (the nearer an overstock store: put Low, take Critical) the farther one. Catches
    /// the operator's output finder (<c>NearestStorage</c>) keeping nearest-first or reading the take priority.
    /// </summary>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public void An_operator_hauls_output_to_the_storage_of_the_highest_put_priority(bool ranked, int expected)
    {
        Rig? built = null;
        StoragePriority Rank(string s, StorageUse use) => !ranked ? StoragePriority.Normal
            : s == built!.Sites[1] ? (use == StorageUse.Put ? StoragePriority.Low : StoragePriority.Critical)
            : s == built.Sites[2] && use == StorageUse.Put ? StoragePriority.Preferred
            : StoragePriority.Normal;
        using var rig = built = new Rig(Database(), Constants, [Well, Tank, Tank], extra: [new Ranks(Rank)]);
        var labourer = rig.Add(0, StatsEnumerated.Labouring, Unit);
        rig.World.RunTick();
        var well = rig.Machine(0);
        well.Output!.Count = 10;
        well.Yield = 0;
        rig.World.Commands.Enqueue(new OperateOrder([labourer], rig.Sites[0]) { Tick = rig.World.Tick });
        int Stored(int site) => rig.Machine(site).Storage!.Items.Where(i => i.Record == Water).Sum(i => i.Quantity);
        for (int t = 0; t < 30000 && Stored(1) + Stored(2) == 0; t++) rig.World.RunTick();

        Assert.True(Stored(expected) > 0 && Stored(3 - expected) == 0, $"near {Stored(1)}, far {Stored(2)}");
    }

    /// <summary>
    /// A storage's own priorities, set from its panel (<see cref="SetStoragePriority"/>): applied to a complete storage of the player's and not to
    /// a machine that is no storage, ranked by <see cref="SimWorld.StorageRank(CharacterId, string, StorageUse, string?)"/> (a level other than
    /// Normal before a priority system's answer, a Forbidden one always), and an operator hauls a full well's water to the farther tank the
    /// player set Preferred for putting. Catches a setting that reached no search or was taken for a non-storage.
    /// </summary>
    [Fact]
    public void A_storages_own_priority_is_set_from_its_panel_and_ranks_the_searches()
    {
        Rig? built = null;
        StoragePriority Modded(string s, StorageUse use) => s == built!.Sites[1] && use == StorageUse.Put ? StoragePriority.Critical
            : StoragePriority.Normal;
        using var rig = built = new Rig(Database(), Constants, [Well, Tank, Tank], extra: [new Ranks(Modded)]);
        var labourer = rig.Add(0, StatsEnumerated.Labouring, Unit);
        rig.World.RunTick();
        void Set(int site, StorageUse use, StoragePriority level) =>
            rig.World.Commands.Enqueue(new SetStoragePriority(rig.Sites[site], use, level) { Tick = rig.World.Tick });
        Set(0, StorageUse.Put, StoragePriority.High);
        Set(1, StorageUse.Put, StoragePriority.Low);
        Set(2, StorageUse.Put, StoragePriority.Preferred);
        Set(2, StorageUse.Take, StoragePriority.Forbidden);
        rig.World.RunTick();
        StoragePriority Rank(int site, StorageUse use) => rig.World.StorageRank(labourer, rig.Sites[site], use, Water);

        Assert.Equal(StoragePriority.Normal, rig.Machine(0).PutPriority);
        Assert.Equal((StoragePriority.Preferred, StoragePriority.Forbidden), (rig.Machine(2).PutPriority, rig.Machine(2).TakePriority));
        Assert.Equal((StoragePriority.Low, StoragePriority.Preferred), (Rank(1, StorageUse.Put), Rank(2, StorageUse.Put)));
        Assert.Equal((StoragePriority.Normal, StoragePriority.Forbidden), (Rank(1, StorageUse.Take), Rank(2, StorageUse.Take)));

        var well = rig.Machine(0);
        well.Output!.Count = 10;
        well.Yield = 0;
        rig.World.Commands.Enqueue(new OperateOrder([labourer], rig.Sites[0]) { Tick = rig.World.Tick });
        int Stored(int site) => rig.Machine(site).Storage!.Items.Where(i => i.Record == Water).Sum(i => i.Quantity);
        for (int t = 0; t < 30000 && Stored(1) + Stored(2) == 0; t++) rig.World.RunTick();

        Assert.True(Stored(2) > 0 && Stored(1) == 0, $"near {Stored(1)}, far {Stored(2)}");
    }

    /// <summary>
    /// A storage's own priorities survive a save round-trip as <c>meitou put priority</c> / <c>meitou take priority</c>, a Normal level writes no
    /// key. Catches a setting lost on reload, or a key written into every saved building.
    /// </summary>
    [Fact]
    public void A_storages_own_priority_saves_and_reads_back()
    {
        const string playerFactionId = "204-gamedata.base";
        var db = Database();
        using var rig = new Rig(db, Constants, [Tank, Tank]);
        rig.Add(0, StatsEnumerated.Labouring, Unit);
        rig.World.RunTick();
        rig.World.Commands.Enqueue(new SetStoragePriority(rig.Sites[0], StorageUse.Put, StoragePriority.Low) { Tick = rig.World.Tick });
        rig.World.Commands.Enqueue(new SetStoragePriority(rig.Sites[0], StorageUse.Take, StoragePriority.Critical) { Tick = rig.World.Tick });
        rig.World.RunTick();

        var builder = new Meitou.Data.Save.SaveBuilder(1);
        builder.AddFaction(playerFactionId, "Nameless", true, 1000, []);
        builder.AddEmptyWorldState();
        Meitou.Simulation.Saving.BuildingSave.Write(builder.Game, rig.World, playerFactionId, 5);
        Meitou.Simulation.Saving.MachineSave.Write(builder.Game, rig.World);
        string dir = Path.Combine(Path.GetTempPath(), "meitou-priority-" + Guid.NewGuid().ToString("N"));
        try
        {
            builder.Game.Write(dir);
            var save = Data.Save.SaveGame.Load(dir);
            var states = Meitou.Simulation.Saving.HeldSave.BuildingStates(save);
            bool Keyed(int site) => states.Values.Any(r => r.StringId.StartsWith(rig.Sites[site], StringComparison.Ordinal)
                && r.Ints.ContainsKey(Meitou.Simulation.Saving.MachineSave.PutPriorityKey));
            using var back = new Rig(db, Constants, []);
            Meitou.Simulation.Saving.BuildingSave.Read(save, back.World, db, playerFactionId, PlayerFaction);
            Meitou.Simulation.Saving.MachineSave.Read(save, back.World, back.Production, back.Items);
            var read = back.World.Machines.Find(rig.Sites[0])!;
            var plain = back.World.Machines.Find(rig.Sites[1])!;

            Assert.Equal((StoragePriority.Low, StoragePriority.Critical), (read.PutPriority, read.TakePriority));
            Assert.Equal((StoragePriority.Normal, StoragePriority.Normal), (plain.PutPriority, plain.TakePriority));
            Assert.True(back.World.Machines.AnyStoragePriority);
            Assert.True(Keyed(0) && !Keyed(1));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// A custom name survives a save round-trip as <c>meitou custom name</c>; a building without one writes no key. Catches a name lost on reload,
    /// or the key written into every saved building.
    /// </summary>
    [Fact]
    public void A_buildings_custom_name_saves_and_reads_back()
    {
        const string playerFactionId = "204-gamedata.base";
        var db = Database();
        using var rig = new Rig(db, Constants, [Tank, Tank]);
        rig.Add(0, StatsEnumerated.Labouring, Unit);
        rig.World.RunTick();
        rig.World.Buildings.Find(rig.Sites[0])!.CustomName = "Overstock";

        var builder = new Meitou.Data.Save.SaveBuilder(1);
        builder.AddFaction(playerFactionId, "Nameless", true, 1000, []);
        builder.AddEmptyWorldState();
        Meitou.Simulation.Saving.BuildingSave.Write(builder.Game, rig.World, playerFactionId, 5);
        string dir = Path.Combine(Path.GetTempPath(), "meitou-name-" + Guid.NewGuid().ToString("N"));
        try
        {
            builder.Game.Write(dir);
            var save = Data.Save.SaveGame.Load(dir);
            var states = Meitou.Simulation.Saving.HeldSave.BuildingStates(save);
            bool Keyed(int site) => states.Values.Any(r => r.StringId.StartsWith(rig.Sites[site], StringComparison.Ordinal)
                && r.Strings.ContainsKey(Meitou.Simulation.Saving.BuildingSave.CustomNameKey));
            using var back = new Rig(db, Constants, []);
            Meitou.Simulation.Saving.BuildingSave.Read(save, back.World, db, playerFactionId, PlayerFaction);

            Assert.Equal("Overstock", back.World.Buildings.Find(rig.Sites[0])!.CustomName);
            Assert.Null(back.World.Buildings.Find(rig.Sites[1])!.CustomName);
            Assert.True(Keyed(0) && !Keyed(1));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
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
    /// A character takes a machine job just inside the original's job range (about 6517, docs/game/ai-tasks.md "Perma-jobs") and skips one just
    /// outside it.
    /// </summary>
    [Fact]
    public void A_machine_job_beyond_the_job_range_is_skipped()
    {
        using var rig = new Rig(Database(), Constants, [Well, Well]);
        var (far, near) = (rig.Add(0, new Vector3(0, 0, 6600), StatsEnumerated.Labouring, Unit),
                rig.Add(1, new Vector3(0, 0, 6400), StatsEnumerated.Labouring, Unit));
        rig.World.RunTick();
        rig.World.Commands.Enqueue(new AddJob([far], Data.Gameplay.Ai.TaskType.OperateMachinery, rig.Sites[0]) { Tick = rig.World.Tick });
        rig.World.Commands.Enqueue(new AddJob([near], Data.Gameplay.Ai.TaskType.OperateMachinery, rig.Sites[1]) { Tick = rig.World.Tick });
        rig.World.RunTicks(2 * ProductionSystem.JobCheckTicks);

        Assert.Equal((-1, 0), (JobOf(rig.World, far), JobOf(rig.World, near)));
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

    [Fact]
    public void Adding_a_job_follows_the_originals_rows_and_a_job_list_saves_and_reads_back()
    {
        using var rig = new Rig(Database(), Constants, [Well, Tank]);
        var cold = new CharacterCold();
        var (a, b) = (rig.Sites[0], rig.Sites[1]);

        // 25 (first aid) becomes the medic job 58; 152 brings its companion 124 on the same target; the switch turns on.
        Assert.True(PermaJobs.Add(cold, Data.Gameplay.Ai.TaskType.FirstAidOrder,
                new PermaJob(Data.Gameplay.Ai.TaskType.FirstAidOrder, null, Data.Save.Hand.Null)));
        Assert.True(PermaJobs.Add(cold, Data.Gameplay.Ai.TaskType.OperateAutomaticMachinery,
                new PermaJob(Data.Gameplay.Ai.TaskType.OperateAutomaticMachinery, a)));
        Assert.Equal([(58, (string?)null), (152, a), (124, a)], cold.Jobs.Select(j => ((int)j.Type, j.Site)));
        Assert.True((cold.Orders & CharacterOrders.Jobs) != 0);

        // The same target twice, and a single-target type twice, are refused; 98 (sleeping) is no job.
        Assert.False(PermaJobs.Add(cold, Data.Gameplay.Ai.TaskType.OperateAutomaticMachinery,
                new PermaJob(Data.Gameplay.Ai.TaskType.OperateAutomaticMachinery, a)));
        Assert.False(PermaJobs.Add(cold, Data.Gameplay.Ai.TaskType.FirstAidOrder, new PermaJob(Data.Gameplay.Ai.TaskType.FirstAidOrder, b)));
        Assert.True(PermaJobs.Add(cold, Data.Gameplay.Ai.TaskType.OperateAutomaticMachinery,
                new PermaJob(Data.Gameplay.Ai.TaskType.OperateAutomaticMachinery, b)));
        Assert.Null(PermaJobs.JobOf(Data.Gameplay.Ai.TaskType.UseBed));

        // A job list saves its switch off and reads back without doubling companions.
        var saved = new CharacterCold();
        PermaJobs.Add(saved, Data.Gameplay.Ai.TaskType.OperateAutomaticMachinery,
                new PermaJob(Data.Gameplay.Ai.TaskType.OperateAutomaticMachinery, a));
        saved.Orders &= ~CharacterOrders.Jobs;
        var ai = new FcsRecord { Type = (int)FcsRecordType.GamestateAi, Name = "ai" };
        Meitou.Simulation.Saving.PermaJobSave.Write(ai, saved, rig.World.Buildings, new Dictionary<string, FcsRecord>());

        Assert.Equal((152, 124, false), (ai.Ints["pjob0"], ai.Ints["pjob1"], ai.Bools["jobs"]));

        var quick = new Meitou.Data.Save.SaveFile();
        quick.Data.Records.Add(new FcsRecord { Type = (int)FcsRecordType.Camera, StringId = "1051", Name = "camera" });
        var back = new CharacterCold { Orders = Orders.PlayerDefaults };
        Meitou.Simulation.Saving.PermaJobSave.Read(ai, null, back, rig.World.Buildings, new Meitou.Data.Save.SaveGame(quick).BuildHandles(),
                new Dictionary<FcsRecord, string>(), new HashSet<string>());

        // Re-adding 152 brings 124 again and the saved 124 is then refused as a duplicate; the switch is read last.
        Assert.Equal(saved.Jobs.Select(j => (j.Type, j.Site)), back.Jobs.Select(j => (j.Type, j.Site)));
        Assert.True((back.Orders & CharacterOrders.Jobs) == 0);
    }

    #endregion

    #region Benches, wells and blueprints

    [Fact, Slow]
    public void The_installed_weapon_and_armour_benches_offer_the_documented_crafts()
    {
        var db = InstallData.BaseGame;

        Assert.SkipWhen(db is null, "Kenshi install not found");

        var constants = GameConstants.FromDatabase(db!);
        using var rig = new Rig(db!, constants, ["2033-gamedata.base", "2262-gamedata.base"]);
        rig.World.RunTick();
        var smith = rig.Machine(0).Data;
        var maker = db!.Find(CraftBench.PlayerWeapons)!;
        var models = db.Find(db.Find("2033-gamedata.base")!.GetReferences("functionality")[0].TargetStringId)!.GetReferences("weapon crafts")
                .Select(r => r.TargetStringId).ToHashSet();
        int types = maker.GetReferences("weapon types").Count(t => db.Find(t.TargetStringId) is { Type: FcsRecordType.Weapon });
        int listed = maker.GetReferences("weapon models").Count(m => models.Contains(m.TargetStringId));

        Assert.Equal(types * listed, smith.Craft!.Options.Count);

        var katana = db.OfType(FcsRecordType.Weapon).First(r => r.Name == "Katana");
        var recipe = smith.Craft.Recipe(db, constants, new CraftOption(CraftKind.Weapon, katana.StringId, null, 30, 1), smith.Inputs);

        Assert.Equal(0.09f * 100 * katana.GetInt("value") / 300f * 2 / constants.ProductionSpeed, recipe.Hours, 0.001f);
        Assert.Equal((smith.Inputs[0].Item, (float)katana.GetInt("material cost")), (recipe.Inputs[0].Item, recipe.Inputs[0].PerItem));

        var bench = rig.Machine(1).Data;
        var hat = db.OfType(FcsRecordType.Armour).First(r => r.Name == "Tricorn Hat");
        float coverage = hat.GetReferences("part coverage")
                .Sum(p => p.TargetStringId == "101-gamedata.quack" ? (int)(p.Values.Value0 * 1.5) : p.Values.Value0) / 100f;
        var hatRecipe = bench.Craft!.Recipe(db, constants, bench.Craft.Options.First(o => o.Item == hat.StringId), bench.Inputs);

        Assert.Equal(MathF.Max(1, coverage * 2.6f) * 0.6f, hatRecipe.Hours, 0.001f);

        var leather = hatRecipe.Inputs.Single(i => i.Item != CraftBench.Fabrics);

        Assert.Equal(coverage, leather.PerItem, 0.001f);
        Assert.Equal(coverage * hat.GetFloat("fabrics amount", 0.2f), hatRecipe.Inputs.Single(i => i.Item == CraftBench.Fabrics).PerItem, 0.001f);

        Assert.DoesNotContain(rig.Production.CraftOptions(rig.World, rig.Sites[0]), o => o.Unlocked);

        rig.World.Research.Set(db, [.. db.OfType(FcsRecordType.Research).Select(r => r.StringId)]);

        Assert.Contains(rig.Production.CraftOptions(rig.World, rig.Sites[0]), o => o.Unlocked);
    }

    /// <summary>
    /// The installed Well (1921) at skill factor 1 yields nothing on ground with no water value (the 0.5 fallback is not the player's), and at yield
    /// 0.5 makes 36 x 0.5 water per game day (docs/game/buildings-production.md "Production"); the Small Research Bench (1875) finishes a free level
    /// 1 research in its hours x G/24 seconds at its output rate 0.85.
    /// </summary>
    [Fact, Slow]
    public void The_installed_well_and_research_bench_work_at_the_documented_rates()
    {
        var db = InstallData.BaseGame;

        Assert.SkipWhen(db is null, "Kenshi install not found");

        var constants = GameConstants.FromDatabase(db!);
        using var rig = new Rig(db!, constants, ["1921-gamedata.base", "1875-gamedata.base"]);
        var labourer = rig.Add(0, StatsEnumerated.Labouring, Unit);
        var scientist = rig.Add(1, StatsEnumerated.Science, Unit);
        rig.World.RunTick();

        Assert.Equal(0f, rig.Machine(0).Yield);

        rig.Machine(0).Yield = 0.5f;
        rig.World.Commands.Enqueue(new OperateOrder([labourer], rig.Sites[0]) { Tick = rig.World.Tick });
        rig.World.Commands.Enqueue(new OperateOrder([scientist], rig.Sites[1]) { Tick = rig.World.Tick });
        rig.World.RunTicks(30);
        var research = ResearchData.LoadAll(db!).First(r => rig.Production.Available(rig.World, r) && r.Cost.Count == 0 && r.Level <= 1);
        rig.World.Commands.Enqueue(new QueueResearch(research.Id) { Tick = rig.World.Tick });

        // Stats rise while operating, so the first quarter day at s ~ 1 is compared (the well's output holds 10).
        float quarter = MachineData.DaySeconds / 4;
        long started = rig.World.Tick;
        float expectedSeconds = research.Hours(constants) * MachineData.DaySeconds / 24 / 0.85f;
        long done = -1;
        while ((rig.World.Tick - started) * rig.World.TickSeconds < quarter)
        {
            rig.World.RunTick();
            if (done < 0 && rig.World.Research.IsDone(research.Id)) done = rig.World.Tick;
        }
        var well = rig.Machine(0).Output!;

        Assert.InRange(well.Count + well.Progress, 36 * 0.5f / 4 * 0.95f, 36 * 0.5f / 4 * 1.1f);
        Assert.True(done > 0, research.Name);
        Assert.InRange((done - started) * rig.World.TickSeconds, expectedSeconds * 0.9f, expectedSeconds * 1.02f);
    }

    /// <summary>
    /// Blueprints (docs/game/buildings-production.md "Blueprints"): every base-game armour, backpack and crossbow gets a priced <c>.TECH.1</c>
    /// research, armour enabling its own craft; a right click on a blueprint whose requirements are unmet keeps it, one with no requirements
    /// completes its research and is used up.
    /// </summary>
    [Fact, Slow]
    public void Gear_blueprints_are_made_at_load_and_a_right_click_learns_one()
    {
        var db = InstallData.BaseGame;

        Assert.SkipWhen(db is null, "Kenshi install not found");

        var tech = db!.Records.Values.Where(r => r.StringId.EndsWith(".TECH.1", StringComparison.Ordinal)).ToList();

        Assert.Equal(GearCount, tech.Count);

        // Priced from the item: only the shackles, worth nothing, give a free blueprint.
        Assert.All(tech,
                r => Assert.True(r.Type == FcsRecordType.Research && r.GetBool("blueprint only") && (r.GetInt("money") > 0
                || db.Find(r.StringId[..^7])!.GetBool("is locked")), r.StringId));

        var armour = db.OfType(FcsRecordType.Armour).First();

        Assert.Contains(db.Find(armour.StringId + ".TECH.1")!.GetReferences("enable armour"), e => e.TargetStringId == armour.StringId);

        var locked = db.OfType(FcsRecordType.Research).First(r => r.GetBool("blueprint only")
                && r.GetReferences("requirements").Any(q => db.Find(q.TargetStringId)?.Type == FcsRecordType.Research));
        var gear = db.Find(armour.StringId + ".TECH.1")!;
        using var rig = new Rig(db, GameConstants.FromDatabase(db), []);
        var who = rig.World.Characters.Spawn(new CharacterHot { Position = At, Task = (byte)CharacterTask.Idle },
            new CharacterCold { Name = "reader", Race = Human, Medical = MedicalState.Create(Human, 50), Inventory = new Inventory(), IsPlayer = true,
                    Faction = PlayerFaction }, 0);
        var inventory = rig.Carried(who);
        inventory.Add(rig.Items.Create(locked.StringId)!);
        inventory.Add(rig.Items.Create(gear.StringId)!);
        void Read(GameRecord research)
        {
            var all = inventory.All().ToList();
            int index = all.FindIndex(i => i.CompanyId == research.StringId);
            var it = all[index];
            rig.World.Commands.Enqueue(new QuickMoveItem(who,
                    new InventoryItemToken(index, it.Record, it.Section, it.X, it.Y, it.Quantity, it.Quality), false,
                    false) { Tick = rig.World.Tick });
            rig.World.RunTick();
        }
        Read(locked);

        Assert.False(rig.World.Research.IsDone(locked.StringId));
        Assert.Contains(inventory.All(), i => i.CompanyId == locked.StringId);

        Read(gear);

        Assert.True(rig.World.Research.IsDone(gear.StringId));
        Assert.DoesNotContain(inventory.All(), i => i.CompanyId == gear.StringId);
        Assert.Contains(rig.World.TakeMessages(), m => m == "Research complete: " + gear.Name);
    }

    #endregion

    #region Installed world and farms

    /// <summary>
    /// Real level generators contain construction progress; fresh NPC fuel generators supply their full rated output, with empty tanks.
    /// </summary>
    [Fact, Slow]
    public void Installed_level_generators_start_complete_in_fresh_zones()
    {
        var install = InstallData.Install;
        Assert.SkipWhen(install is null, "Kenshi install not found");

        // Private copy: this test mutates the database with db.Apply below.
        var db = GameDatabase.Load(LoadOrder.BaseGame(install!));
        var levels = InstallData.Levels!;
        var generators = levels.Buildings().Where(b => db.Find(b.BuildingId) is { } record
            && MachineData.From(db, record) is { IsGenerator: true }).ToArray();
        var at = At + new Vector3(30, 0, 0);
        var buildings = new List<TownBuilding>();
        int withState = 0, withProgress = 0;
        float expected = 0;
        foreach (var placement in generators)
        {
            var state = placement.StateId is { } id ? levels.Zones[placement.Zone].Find(id) : null;
            if (state is not null) withState++;
            if (state?.Floats.ContainsKey("construction progress") == true) withProgress++;

            var data = MachineData.From(db, db.Find(placement.BuildingId)!)!;
            if (data.IsWind) continue;

            buildings.Add(new TownBuilding(placement.InstanceId, placement.BuildingId, "Level generator", at, 0, false, false, [])
            {
                Zone = placement.Zone, LevelState = state,
            });
            expected += data.PowerOutput;
        }

        Assert.Equal(170, generators.Length);
        Assert.Equal(170, withState);
        Assert.Equal(170, withProgress);
        Assert.Equal(47, buildings.Count);
        var file = new FcsFile();
        file.Records.AddRange([Function("probe-load", 12, 0), Powered(Building("probe-consumer", "Probe consumer", "probe-load"), -10000)]);
        db.Apply(file, "probe.mod");
        var site = new TownSite(0, new TownData { Id = "npc", Name = "NPC town", Type = TownType.Town }, at, new ZoneCoordinate(32, 32))
        {
            Buildings = buildings,
        };
        var population = new PopulationData { Db = db, Sites = [site], Factions = [] };
        using var rig = new Rig(db, GameConstants.FromDatabase(db), ["probe-consumer"], town: 0, population: population);
        rig.World.RunTicks(6);

        Assert.Equal(expected, rig.Machine(0).Granted);
        TestContext.Current.TestOutputHelper?.WriteLine($"Generators {generators.Length}; states {withState}; progress {withProgress}; "
            + $"missing progress {withState - withProgress}; fuel {buildings.Count}; fresh fuel output {expected}.");
    }

    /// <summary>
    /// The installed Small Generator (1976, 40) with Upgraded Small Generators gives 55; the Battery Bank (1855, rate 40, store 60) with Battery
    /// Power, Advanced Battery Power, Battery Capacity and Advanced Battery Capacity charges at 60 into 180; the Wind Generator (1999, 50, no fuel)
    /// gives its output x its blades' wind share (wind 10 to 50: half at 30) (docs/game/buildings-production.md "Power"). The resource storages take
    /// only their resource.
    /// </summary>
    [Fact, Slow]
    public void The_installed_generators_and_battery_take_their_research_improvements_and_storages_their_resource()
    {
        var db = InstallData.BaseGame;

        Assert.SkipWhen(db is null, "Kenshi install not found");

        using var rig = new Rig(db!, GameConstants.FromDatabase(db!), ["1976-gamedata.base", "1855-gamedata.base", "1999-gamedata.base"]);
        string[] names = ["Upgraded Small Generators", "Battery Power", "Advanced Battery Power", "Battery Capacity", "Advanced Battery Capacity"];
        rig.World.Research.Set(db!, [.. names.Select(n => db!.OfType(FcsRecordType.Research).First(r => r.Name == n).StringId)]);
        rig.World.Weather = new Wind(30);
        rig.World.RunTick();
        rig.Production.Ensure(rig.World, rig.World.Buildings.Find(rig.Sites[0])!)!.Inputs[0].Count = 10;
        rig.World.RunTicks(2);
        var (generator, battery, wind) = (rig.Machine(0), rig.Machine(1), rig.Machine(2));

        Assert.True(wind.Data.IsWind && !generator.Data.IsWind && battery.Data.IsBattery);
        Assert.Equal((55f, 25f, 60f, 180f), (generator.Demand, wind.Demand, battery.Granted, battery.Store));

        // The Water Tower (1950) takes only Water and Storage: Ore only Raw Iron (1866), both resource storages with stacks x 100
        // (docs/game/buildings-production.md "Storage").
        var tower = MachineData.From(db!, db!.Find("1950-gamedata.base")!)!;
        var ore = MachineData.From(db!, db!.OfType(FcsRecordType.Building).First(r => r.Name == "Storage: Ore"))!;
        string water = db!.OfType(FcsRecordType.Item).First(r => r.Name == "Water").StringId, iron = "1866-gamedata.base";

        Assert.True(tower.IsStorage && ore.IsStorage);
        Assert.Equal((true, false, false, true),
                (tower.Accepts(water, FcsRecordType.Item), tower.Accepts(iron, FcsRecordType.Item), ore.Accepts(water, FcsRecordType.Item),
                ore.Accepts(iron, FcsRecordType.Item)));
        Assert.Equal((100f, 100f), (tower.StackBonusMult, ore.StackBonusMult));
    }

    /// <summary>
    /// An NPC town's wind generator (the installed Wind Generator, 1999, rated 50, wind 10 to 50) powers a player machine that resolves to the town:
    /// at wind 30 it gives half its output, at no wind nothing (docs/game/buildings-production.md "Power").
    /// </summary>
    [Theory, Slow]
    [InlineData(30f, true)]
    [InlineData(0f, false)]
    public void An_npc_towns_installed_wind_generator_powers_a_machine_that_resolves_there(float wind, bool powered)
    {
        var db = InstallData.BaseGame;

        Assert.SkipWhen(db is null, "Kenshi install not found");
        string? windId = WindGeneratorId(db!);
        Assert.SkipWhen(windId is null, "this data set has no Wind Generator");

        var consumer = db!.OfType(FcsRecordType.Building).First(r => MachineData.From(db, r) is { IsConsumer: true, IsLight: false, Farm: null, PowerOperators: 0 }).StringId;
        var at = At + new Vector3(30, 0, 0);
        var zone = new ZoneCoordinate(32, 32);
        var site = new TownSite(0, new TownData { Id = "npc", Name = "Npc Town", Type = TownType.Town }, at, zone)
        {
            Buildings = [new TownBuilding("wind", windId!, "Wind Generator", at, 0, false, false, []) { Zone = zone }],
        };
        var population = new PopulationData { Db = db, Sites = [site], Factions = [] };
        using var rig = new Rig(db, GameConstants.FromDatabase(db), [consumer], town: 0, population: population);
        rig.World.Weather = new Wind(wind);
        rig.World.RunTicks(6);

        Assert.Equal(powered, rig.Machine(0).HasPower);
        Assert.Equal(powered, rig.Machine(0).Granted > 0);
    }

    /// <summary>
    /// An NPC town's frame also holds the town's machine-class level buildings as consumers (<c>FUN_14092cd60</c> shares the generation over all of
    /// them): the installed Wind Generator at full wind (50) with three level turrets (function 12) drawing 5 each leaves a player machine drawing
    /// 40 only 35, satisfaction 0.875; without the turrets it gets its 40 (docs/game/buildings-production.md "Power").
    /// </summary>
    [Theory, Slow]
    [InlineData(3, 35f)]
    [InlineData(0, 40f)]
    public void An_npc_towns_turrets_take_their_draw_from_the_wind_a_player_machine_shares(int turrets, float granted)
    {
        var db = InstallData.BaseGame;

        Assert.SkipWhen(db is null, "Kenshi install not found");
        string? windId = WindGeneratorId(db!);
        Assert.SkipWhen(windId is null, "this data set has no Wind Generator");

        var consumer = db!.OfType(FcsRecordType.Building).First(r => MachineData.From(db, r) is
            { IsConsumer: true, IsLight: false, Farm: null, PowerOperators: 0, PowerOutput: -40 }).StringId;
        var turret = db.OfType(FcsRecordType.Building).First(r => MachineData.From(db, r) is { Function: 12, PowerOutput: -5 }).StringId;
        var at = At + new Vector3(30, 0, 0);
        var zone = new ZoneCoordinate(32, 32);
        var buildings = new List<TownBuilding> { new("wind", windId!, "Wind Generator", at, 0, false, false, []) { Zone = zone } };
        for (int i = 0; i < turrets; i++) buildings.Add(new TownBuilding("turret" + i, turret, "Turret", at, 0, false, false, []) { Zone = zone });
        var site = new TownSite(0, new TownData { Id = "npc", Name = "Npc Town", Type = TownType.Town }, at, zone) { Buildings = buildings };
        var population = new PopulationData { Db = db, Sites = [site], Factions = [] };
        using var rig = new Rig(db, GameConstants.FromDatabase(db), [consumer], town: 0, population: population);
        rig.World.Weather = new Wind(50);
        rig.World.RunTicks(6);

        Assert.Equal(granted, rig.Machine(0).Granted, 0.01f);
        Assert.Equal(granted / 40, rig.Machine(0).Power, 0.001f);
    }

    /// <summary>
    /// Inspecting a town's Double-Barrel Harpoon Turret reads its saved shots and gun stats before a worker arrives.
    /// </summary>
    [Fact, Slow]
    public void Inspecting_a_town_turret_shows_its_gun_and_saved_ammunition()
    {
        var db = InstallData.BaseGame;
        Assert.SkipWhen(db is null, "Kenshi install not found");

        const string turret = "2869-gamedata.base";
        var catalog = new TurretCatalog(db!);
        var gun = Assert.IsType<TurretGun>(catalog.Get(turret));
        var zone = new ZoneCoordinate(32, 32);
        var building = new TownBuilding("turret", turret, "Double-Barrel Harpoon Turret", At, 0, false, false, [])
        {
            Zone = zone,
            Turret = new TurretPost(At, 0, 10, gun.Gun.StringId, null),
        };
        var town = new TownSite(0, new TownData { Id = "npc", Name = "Town", Type = TownType.Town }, At, zone) { Buildings = [building] };
        var population = new PopulationData { Db = db!, Sites = [town], Factions = [] };
        var combat = new CombatSystem([], CombatFixtures.Constants, BaseGame, BodyOptions.Default, DuelFixture.Lengths)
        {
            TurretGuns = catalog,
            Towns = population,
        };
        using var rig = new Rig(db!, Constants, [], snapshots: true, population: population, extra: [combat]);
        var state = Rec("turret-state", FcsRecordType.GamestateBuilding, "Turret state");
        state.Ints["current shots"] = 1;
        rig.World.Fixtures.Saved = new Dictionary<string, FcsRecord> { [building.Key] = state };
        rig.World.Player.InspectedBuilding = building.Key;
        rig.World.RunTick();

        var panel = Assert.IsType<TurretPanelView>(rig.World.Snapshot.InspectedTurret);
        Assert.Equal(building.Key, panel.Instance);
        Assert.Equal((1, 2, gun.Gun.Range), (panel.Loaded, panel.Shots, panel.Range));
        Assert.Equal(MachinePanel.Turret, rig.World.Snapshot.InspectedTownMachine?.Panel);
        Assert.Null(rig.World.Machines.Find(ProductionSystem.TownWorkPrefix + building.Key));
    }

    /// <summary>
    /// The foliage of the middle zone (32, 32) holds Iron Resource rocks; an ore mine standing on one yields the rock's own yield, which is between
    /// 0.1 and 1 (docs/game/buildings-production.md "Resources").
    /// </summary>
    [Fact, Slow]
    public void The_installed_world_has_iron_rocks_an_ore_mine_finds()
    {
        var db = InstallData.BaseGame;

        Assert.SkipWhen(db is null || InstallData.Levels is null, "Kenshi install not found");

        var install = InstallData.Install!;
        using var nodes = new FoliageResourceNodes(new FoliageWorld(install, db!, InstallData.Levels!), db!);
        var (x, z) = WorldLayout.ZoneOrigin(new ZoneCoordinate(32, 32));
        var rocks = nodes.Near(ResourceField.IronResource, (float)x + WorldLayout.ZoneSize / 2f, (float)z + WorldLayout.ZoneSize / 2f,
                WorldLayout.ZoneSize / 2f);

        Assert.NotEmpty(rocks);

        var field = new ResourceField(db!, BiomeMap.Create(db!, WeatherAreas.Load(install)), nodes);
        float own = field.NodeYield(ResourceField.IronResource, rocks[0].Position);

        Assert.InRange(own, 0.1f, 1f);
        Assert.Equal(own, field.Yield(ResourceField.IronResource, rocks[0].Position));
    }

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

    /// <summary>
    /// A well a mod holds makes nothing, and its labourer, whose jobs are that well then another, goes on to the other. Catches a hold that
    /// stopped the output but kept the operator standing at it.
    /// </summary>
    [Fact]
    public void A_held_well_makes_nothing_and_its_operator_goes_on_to_the_next_job()
    {
        var hold = new TestHold();
        using var rig = new Rig(Database(), Constants, [Well, Well], extra: [hold]);
        rig.World.Buildings.AddTown(At, PlayerFaction);
        var labourer = rig.Add(0, StatsEnumerated.Labouring, Unit);
        rig.World.RunTick();
        hold.Paused.Add((rig.Sites[0], Water));
        rig.World.Commands.Enqueue(new AddJob([labourer], Data.Gameplay.Ai.TaskType.OperateMachinery, rig.Sites[0]) { Tick = rig.World.Tick });
        rig.World.Commands.Enqueue(new AddJob([labourer], Data.Gameplay.Ai.TaskType.OperateMachinery, rig.Sites[1]) { Tick = rig.World.Tick });
        var cold = rig.World.Characters.Cold(labourer.Slot)!;
        var well = rig.Machine(0);
        rig.World.RunTick();
        var (count, progress) = (well.Output!.Count, well.Output.Progress);
        int atHeld = 0;
        for (int t = 0; t < 3000 && !(cold.Operating && cold.OperateSite == rig.Sites[1]); t++)
        {
            rig.World.RunTick();
            if (cold.OperateSite == rig.Sites[0]) atHeld++;
        }

        Assert.Equal((count, progress), (well.Output!.Count, well.Output.Progress));
        Assert.True(cold.Operating && cold.OperateSite == rig.Sites[1] && atHeld == 0, $"operating {cold.OperateSite}, {atHeld} ticks at the held well");
    }

    /// <summary>
    /// A bench whose queued item a mod holds works no craft; released, its crafter finishes it. Catches a hold that only production machines obeyed.
    /// </summary>
    [Fact]
    public void A_held_bench_works_no_craft()
    {
        var hold = new TestHold();
        using var rig = new Rig(Database(), Constants, [Workshop], extra: [hold]);
        rig.World.Buildings.AddTown(At, PlayerFaction);
        var worker = rig.Add(0, StatsEnumerated.Engineering, Unit, (Crop, 5));
        rig.World.RunTick();
        rig.World.Commands.Enqueue(new QueueCraft(rig.Sites[0], Gadget, 2) { Tick = rig.World.Tick });
        hold.Paused.Add((rig.Sites[0], Gadget));
        rig.World.RunTick();
        rig.Put(worker, Crop, 0, 0);
        rig.World.Commands.Enqueue(new OperateOrder([worker], rig.Sites[0]) { Tick = rig.World.Tick });
        var craft = rig.Machine(0).Craft!;
        for (int t = 0; t < 600; t++) rig.World.RunTick();

        Assert.Equal((2, 0f), (craft.Queue.Count, craft.Queue[0].Progress));

        hold.Paused.Clear();
        rig.World.Commands.Enqueue(new OperateOrder([worker], rig.Sites[0]) { Tick = rig.World.Tick });
        for (int t = 0; t < 4000 && craft.Done.Count == 0; t++) rig.World.RunTick();

        Assert.NotEmpty(craft.Done);
    }

    /// <summary>
    /// A farm whose crop a mod holds, all harvested, is not replanted until the hold lets go. Catches a hold that let the farm replant and grow a
    /// crop nobody may harvest.
    /// </summary>
    [Fact]
    public void A_held_farm_waits_to_replant()
    {
        var hold = new TestHold();
        using var rig = new Rig(Database(), Constants, [Farm], extra: [hold]);
        rig.World.Buildings.AddTown(At, PlayerFaction);
        rig.World.RunTick();
        var farm = rig.Machine(0);
        hold.Paused.Add((rig.Sites[0], farm.Output!.Recipe.Item));
        farm.Farm!.Harvested = farm.Farm.Plants.Length;
        for (int t = 0; t < 200; t++) rig.World.RunTick();

        Assert.Equal(farm.Farm.Plants.Length, farm.Farm.Harvested);

        hold.Paused.Clear();
        rig.World.RunTick();
        rig.World.RunTick();

        Assert.Equal(0, farm.Farm.Harvested);
    }

    /// <summary>
    /// A hold that throws pauses nothing, and its fault enters the state hash. Catches one broken mod stopping or crashing the world's machines.
    /// </summary>
    [Fact]
    public void A_throwing_hold_pauses_nothing_and_is_hashed()
    {
        using var broken = new Rig(Database(), Constants, [Well], extra: [new TestHold { Broken = true }]);
        using var plain = new Rig(Database(), Constants, [Well], extra: [new TestHold()]);
        foreach (var rig in new[] { broken, plain })
        {
            rig.World.Buildings.AddTown(At, PlayerFaction);
            for (int t = 0; t < 60; t++) rig.World.RunTick();
        }

        Assert.Equal((plain.Machine(0).Output!.Count, plain.Machine(0).Output!.Progress),
            (broken.Machine(0).Output!.Count, broken.Machine(0).Output!.Progress));
        Assert.NotEqual(plain.World.StateHash(), broken.World.StateHash());
    }

    #endregion
}
