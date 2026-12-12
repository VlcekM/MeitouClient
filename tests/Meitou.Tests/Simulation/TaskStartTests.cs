using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Factions;
using Meitou.Simulation.FirstAid;
using Meitou.Simulation.Items;
using Meitou.Simulation.Kidnap;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using Meitou.Tests.Combat;
using static Meitou.Tests.Bodies.BodyFixtures;
using static Meitou.Tests.Combat.CombatFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The one task start path (docs/simulation.md "Task starts"): what a start does to the character's fight.
/// </summary>
public class TaskStartTests
{
    /// <summary>
    /// The fixture's Greenlander, carriable like every base race but the Leviathan.
    /// </summary>
    static readonly RaceData Person = new() { StringId = "17-c", Name = "Greenlander", StatMultipliers = Human.StatMultipliers,
            Anatomy = Human.Anatomy, Carriable = true };

    const string Well = "60-t", Shed = "61-t", Bed = "62-t", Cage = "63-t", Store = "64-t";

    /// <summary>
    /// The first aid kits, a well (an operable mine), a shed (4 Building Materials), a bed and a cage.
    /// </summary>
    static GameDatabase Database()
    {
        var db = FirstAidTests.KitDatabase();
        static FcsRecord Rec(string id, FcsRecordType type, string name) => new() { StringId = id, Flags = 0x10, Name = name, RecordType = type };
        var water = Rec("50-t", FcsRecordType.Item, "Water");
        water.Floats["weight kg"] = 1;
        var wellFn = Rec("80-t", FcsRecordType.BuildingFunctionality, "80-t");
        wellFn.Ints["function"] = MachineData.MineFunction;
        wellFn.Ints["stat used"] = (int)StatsEnumerated.Labouring;
        wellFn.References["produces"] = [new FcsReference("50-t", 10, 0, 0)];
        var well = Rec(Well, FcsRecordType.Building, "Test Well");
        well.References["functionality"] = [new FcsReference("80-t", 0, 0, 0)];
        var shed = Rec(Shed, FcsRecordType.Building, "Test Shed");
        shed.Ints["build materials"] = 4;
        var bedFn = Rec("90-t", FcsRecordType.BuildingFunctionality, "90-t");
        bedFn.Ints["function"] = TownBuildings.BedFunction;
        var bed = Rec(Bed, FcsRecordType.Building, "Test Bed");
        bed.References["functionality"] = [new FcsReference("90-t", 0, 0, 0)];
        var cageFn = Rec("91-t", FcsRecordType.BuildingFunctionality, "91-t");
        cageFn.Ints["function"] = TownBuildings.CageFunction;
        cageFn.Floats["use range"] = 25;
        var cage = Rec(Cage, FcsRecordType.Building, "Test Cage");
        cage.References["functionality"] = [new FcsReference("91-t", 0, 0, 0)];
        var storeFn = Rec("92-t", FcsRecordType.BuildingFunctionality, "92-t");
        storeFn.Ints["function"] = MachineData.ResourceStorageFunction;
        var store = Rec(Store, FcsRecordType.Building, "Test Store");
        store.Bools["has inventory"] = true;
        store.References["functionality"] = [new FcsReference("92-t", 0, 0, 0)];
        var file = new FcsFile();
        file.Records.AddRange([water, wellFn, well, shed, bedFn, bed, cageFn, cage, storeFn, store]);
        db.Apply(file, "buildings.mod");
        return db;
    }

    /// <summary>
    /// A player's fighter (attacking a far enemy, so no blow lands) with a medkit and a splint kit, sneaking, and with <paramref name="carrying"/> a
    /// downed mate on its shoulder; a hurt mate, a downed NPC, an awake NPC, a second enemy and a prisoner; the player's well, an unfinished shed, a
    /// bed, an empty cage and the prisoner's locked one, and an item on the ground; the movement, first aid, body, carry, bed, construction,
    /// production, combat, crime, arrest and lock systems in the game's order; <paramref name="decide"/> adds feeding and retaliation after combat
    /// and town duties after carrying, with an outpost and a store round the rig (the decision step's self-defence and food goals);
    /// <paramref name="senses"/> adds the aggro system's looks (attack on sight off) after retaliation, over <paramref name="relations"/> (the combat
    /// system reads them too) when given; <paramref name="ai"/> adds the AI system after the player's, the senses (Self preservation's threats) and
    /// puts every character in a squad (the chooser runs only for a character with a platoon, <c>FUN_1405112b0</c>); with <paramref name="senses"/>
    /// too, the factions, the player's listing goal 15 Protect allies; <paramref name="flee"/> adds the flee step after the senses.
    /// </summary>
    internal sealed class Rig : IDisposable
    {
        public SimWorld World { get; }
        public CombatSystem Combat { get; }
        public CharacterId Fighter, Enemy, OtherEnemy, Mate, Carried, Downed, Awake, Prisoner;
        public string WellSite = "", ShedSite = "", BedFixture = "", EmptyCage = "", LockedCage = "", StoreSite = "";
        public int Item;
        readonly OpenGroundWalkability _walk = new(SyntheticTown.Ground);
        internal readonly ItemFactory Items;

        /// <summary>
        /// The population data the rig's systems and fixtures are made from.
        /// </summary>
        internal readonly PopulationData Data;

        /// <summary>
        /// With <c>ai</c>, the player's squad every player character joins (each NPC gets a squad of its own); null without.
        /// </summary>
        readonly Squad? _playerSquad;

        public Rig(bool carrying, bool decide = false, bool slaves = false, bool senses = false, FactionRelations? relations = null,
                bool ai = false, bool flee = false)
        {
            var db = Database();
            if (ai && senses) AddFactions(db);
            var data = Data = PopulationData.Create(db, []);
            Items = new ItemFactory(db, BaseGame);
            Combat = new CombatSystem(KatanaTechniques(), Constants, BaseGame, BodyOptions.Default, DuelFixture.Lengths,
                    new CombatOptions { SelfApproach = false, TickMedical = false });
            var carry = new CarrySystem(BaseGame, BodyOptions.Default);
            var crime = new CrimeSystem(data.Relations);
            var systems = new List<ITickSystem>
            {
                new PlayerSystem(), new MovementSystem(new PathService(_walk, true)), new FirstAidSystem(BaseGame, BodyOptions.Default, Items,
                        new FirstAidSettings { AutoNpcs = false }),
                new BodySystem(BaseGame, BodyOptions.Default), carry, new BedSystem(data) { Carry = carry },
                new ConstructionSystem(db, BaseGame, BodyOptions.Default, Items, [], ""), new ProductionSystem(db, BaseGame, BodyOptions.Default,
                        Items, null), Combat,
                crime, new ArrestSystem(crime, BaseGame) { Carry = carry }, new LockSystem(BaseGame, BodyOptions.Default) { Crimes = crime },
            };
            // The decision step's goals (docs/simulation.md "Decision step"): food on the ground and self-defence, in the game's order after combat.
            if (decide)
            {
                systems.Insert(systems.IndexOf(carry) + 1, new TownDutySystem(data, new PopulationSystem(data), carry));
                systems.InsertRange(systems.IndexOf(Combat) + 1, [new FeedSystem(Items), new RetaliationSystem(Combat)]);
                // The senses the protect-allies finder and Self preservation's threats read (15 and 32, docs/game/ai-tasks.md "Combat goals");
                // attack on sight stays off so the other scenarios are not changed.
                if (senses || ai)
                {
                    var aggro = new AggroSystem(relations ?? data.Relations, new AggroSettings { AttackOnSight = false });
                    systems.Insert(systems.IndexOf(Combat) + 3, aggro);

                    // A failed stealth knock-out puts its attacker on the victim's threats (the game's wiring, StandardSystems).
                    if (ai) (aggro.Combat, carry.Aggro) = (Combat, aggro);

                    // The flee step runs the goals' and Self preservation's runs, after the looks as in the game.
                    if (flee) systems.Insert(systems.IndexOf(aggro) + 1, new FleeSystem(relations ?? data.Relations, Combat));
                }
            }
            // The chooser's goals on the ladder's rungs (Self preservation, Protect allies) are the AI's, after the player's as in the game.
            if (ai) systems.Insert(1, new AiSystem(data) { ThreatSource = Combat });
            // The slaves' Obedient Slave job (187) is the captive system's.
            if (slaves) systems.Add(new CaptiveSystem(data, Combat));
            World = new SimWorld(new WorldSettings { Seed = 7, PublishSnapshots = false }, _walk, systems);
            if (relations is not null) Combat.Relations = relations;
            World.Player.Faction = 1;
            if (ai)
            {
                _playerSquad = new Squad { Id = World.Squads.NextId(), TemplateId = "p", Faction = 1 };
                World.Squads.Add(_playerSquad);
                World.Player.Squad = _playerSquad.Id;
            }

            string Site(string record, float x, float z, bool complete)
            {
                var p = new Vector3(x, 300, z);
                string id = World.Buildings.NewId(WorldLayout.ZoneOf(p.X, p.Z));
                World.Buildings.Add(new BuildSite { Id = id, Record = record, Position = p, Owner = 1, Materials = [], Complete = complete });
                return id;
            }
            WellSite = Site(Well, 700, 2000, complete: true);
            ShedSite = Site(Shed, 700, 2300, complete: false);
            string Fixture(string record, float x, float z)
            {
                var site = World.Buildings.Find(Site(record, x, z, complete: true))!;
                World.Fixtures.RegisterPlayerBuilding(World, data, site);
                return World.Fixtures.OfBuilding(site.Id).Single().Id;
            }
            BedFixture = Fixture(Bed, 900, 1600);
            EmptyCage = Fixture(Cage, 1000, 1600);
            LockedCage = Fixture(Cage, 1100, 1600);
            if (decide)
            {
                // The player's outpost round the rig with a store (Getting food's, 243).
                int town = World.Buildings.AddTown(new Vector3(1000, 300, 2000), 1).Number;
                StoreSite = Site(Store, 1100, 2000, complete: true);
                World.Buildings.Find(StoreSite)!.Town = town;
            }
            World.GroundItems.Drop(Items.Create("72-t")!, new Vector3(1000, 300, 1800), 0);
            Item = World.GroundItems.All[^1].Id;
            Fighter = Add(1000, 2000, player: true, "72-t", "74-t");
            Mate = Add(1040, 2000, player: true);
            Carried = Add(1000, 2000, player: true);
            Downed = Add(1060, 2040, player: false);
            Awake = Add(1080, 2060, player: false);
            Enemy = Add(1500, 2000, player: false);
            OtherEnemy = Add(1500, 2100, player: false);
            Prisoner = Add(1100, 1600, player: false);
            World.Fixtures.Imprison(World, Prisoner, World.Fixtures.Find(LockedCage)!);
            World.Fixtures.Find(LockedCage)!.Lock!.Locked = true;
            Cold(Mate).Medical!.Parts[RLeg].Flesh = Cold(Mate).Medical!.Parts[RLeg].MaxHp * 0.2f;
            Cold(Mate).Medical!.Parts[RLeg].Bandage = Cold(Mate).Medical!.Parts[RLeg].MaxHp * 0.05f;   // a splint goes on a bandaged part
            Cold(Carried).Medical!.KnockOut(1000);
            Cold(Downed).Medical!.KnockOut(1000);
            if (carrying) (Cold(Fighter).Carrying, Cold(Carried).CarriedBy) = (Carried, Fighter);
            Cold(Fighter).Orders |= CharacterOrders.Sneak;
            Say(new AttackOrder([Fighter], Enemy) { Tick = 0, Picked = true });
        }

        /// <summary>
        /// Factions 0 (none), 1 (the player's, 204 Nameless, whose <c>AI Goals</c> list 15 Protect allies: AI_TASK 957, priority 3, weight 1, so a
        /// player character holds goal 15, docs/game/ai-tasks.md "Combat goals") and 2 (the NPCs').
        /// </summary>
        static void AddFactions(GameDatabase db)
        {
            var protect = new FcsRecord { StringId = "957-t", Flags = 0x10, Name = "Protect allies", RecordType = FcsRecordType.AiTask };
            protect.Ints["enum"] = (int)TaskType.ProtectAllies;
            protect.Ints["classification"] = (int)TaskPriority.Urgent;
            var nameless = new FcsRecord { StringId = FactionData.PlayerId, Flags = 0x10, Name = "Nameless", RecordType = FcsRecordType.Faction };
            nameless.References["AI Goals"] = [new FcsReference(protect.StringId, 0, 100, 0)];
            var file = new FcsFile();
            file.Records.AddRange([protect,
                new FcsRecord { StringId = "0-f", Flags = 0x10, Name = "none", RecordType = FcsRecordType.Faction }, nameless,
                new FcsRecord { StringId = "2-f", Flags = 0x10, Name = "npcs", RecordType = FcsRecordType.Faction }]);
            db.Apply(file, "factions.mod");
        }

        internal CharacterId Add(float x, float z, bool player, params string[] kits)
        {
            var cold = new Combatant { Name = "C" + World.Characters.HighWater }.MakeCold();
            cold.Race = Person;
            cold.Stats![StatsEnumerated.Medic] = 50;
            cold.Inventory = new Inventory();
            foreach (var k in kits) cold.Inventory.Add(Items.Create(k)!);
            cold.IsPlayer = player;
            cold.Faction = player ? 1 : 2;
            var id = World.Characters.Spawn(new CharacterHot { Position = new Vector3(x, 300, z), MaxSpeed = 40, WalkSpeed = 15 }, cold, 0);
            if (_playerSquad is not null) Join(id, player ? _playerSquad : null);

            return id;
        }

        /// <summary>
        /// Puts the character in <paramref name="squad"/>, or in a new squad of its own faction when null (it leads it); every character the chooser
        /// decides has a platoon (<c>FUN_1405112b0</c>).
        /// </summary>
        internal void Join(CharacterId id, Squad? squad)
        {
            var cold = Cold(id);
            if (cold.SquadId >= 0) World.Squads.Find(cold.SquadId)!.Members.Remove(id);
            if (squad is null)
            {
                squad = new Squad { Id = World.Squads.NextId(), TemplateId = "t", Faction = cold.Faction };
                World.Squads.Add(squad);
            }

            cold.SquadId = squad.Id;
            squad.Members.Add(id);
            if (squad.Leader.IsNone) squad.Leader = id;
        }

        public CharacterCold Cold(CharacterId id) => World.Characters.Cold(id.Slot)!;
        public CharacterTask Task(CharacterId id) => (CharacterTask)World.Characters.Previous[id.Slot].Task;
        public void Say(SimCommand c) => World.Commands.Enqueue(c);
        public void Dispose() => World.Dispose();
    }

    /// <summary>
    /// The converted order starts given to a fighting character, by name, with the act-out each starts (M3b and M3c add theirs).
    /// </summary>
    public static string[] Orders => ["move", "follow", "bodyguard", "stop", "first aid", "splint", "rest", "medic", "pick up", "kidnap", "loot",
        "open inventory", "stealth ko", "put down", "operate", "prospect", "build", "dismantle", "use bed", "put in bed", "pick lock", "set free",
        "get in cage", "force lock", "pick up item", "put in cage", "attack"];

    internal static (SimCommand Order, CharacterTask Task) Order(Rig rig, string name, long tick)
    {
        var f = rig.Fighter;
        SimCommand order = name switch
        {
            "move" => new MoveOrder([f], new Vector3(900, 0, 1900)) { Tick = tick },
            "follow" => new FollowOrder([f], rig.Mate) { Tick = tick },
            "bodyguard" => new FollowOrder([f], rig.Mate) { Tick = tick, Guard = true },
            "stop" => new StopCommand([f]) { Tick = tick },
            "first aid" => new TreatOrder([f], rig.Mate) { Tick = tick },
            "splint" => new SplintOrder([f], rig.Mate) { Tick = tick },
            "rest" => new RestOrder([f]) { Tick = tick },
            "medic" => new MedicJobCommand([f], Job: false) { Tick = tick },
            "pick up" => new PickUpOrder([f], rig.Downed) { Tick = tick },
            "kidnap" => new PickUpOrder([f], rig.Downed) { Tick = tick, Kidnap = true },
            "loot" => new LootOrder([f], rig.Downed) { Tick = tick },
            "open inventory" => new OpenLootOrder([f], rig.Downed) { Tick = tick },
            "stealth ko" => new StealthKoOrder([f], rig.Awake) { Tick = tick },
            "put down" => new PutDownOrder([f]) { Tick = tick },
            "operate" => new OperateOrder([f], rig.WellSite) { Tick = tick },
            "prospect" => new ProspectOrder(f) { Tick = tick },
            "build" => new BuildOrder([f], rig.ShedSite) { Tick = tick },
            "dismantle" => new DismantleOrder([f], rig.WellSite) { Tick = tick },
            "use bed" => new UseBedOrder([f], rig.BedFixture) { Tick = tick },
            "put in bed" => new PutInBedOrder([f], rig.BedFixture) { Tick = tick },
            "pick lock" => new PickLockOrder([f], CharacterId.None) { Tick = tick, Cage = rig.LockedCage },
            "set free" => new SetFreeOrder([f], rig.Prisoner) { Tick = tick },
            "get in cage" => new GetInCageOrder([f], rig.EmptyCage) { Tick = tick },
            "force lock" => new ForceLockOrder([f], rig.LockedCage, LockForce.Strength) { Tick = tick },
            "pick up item" => new PickUpItemOrder([f], rig.Item) { Tick = tick },
            "put in cage" => new PutInCageOrder([f]) { Tick = tick, Cage = rig.EmptyCage },
            "attack" => new AttackOrder([f], rig.OtherEnemy) { Tick = tick, Picked = true },
            _ => throw new ArgumentException(name),
        };
        var task = name switch
        {
            "move" => CharacterTask.GoTo,
            "follow" or "bodyguard" => CharacterTask.Follow,
            "stop" => CharacterTask.Idle,
            "first aid" or "splint" or "medic" => CharacterTask.Treat,
            "rest" => CharacterTask.Rest,
            "pick up" or "kidnap" => CharacterTask.PickUp,
            "loot" or "open inventory" => CharacterTask.Loot,
            "stealth ko" => CharacterTask.StealthKo,
            "put down" => CharacterTask.PutDown,
            "operate" => CharacterTask.Operate,
            "prospect" => CharacterTask.Prospect,
            "build" => CharacterTask.Build,
            "dismantle" => CharacterTask.Dismantle,
            "use bed" => CharacterTask.Sleep,
            "put in bed" or "pick lock" or "set free" or "get in cage" or "force lock" or "pick up item" or "put in cage" => CharacterTask.GoTo,
            _ => CharacterTask.Attack,
        };
        return (order, task);
    }

    const int H = Repertoire.Human, I = Repertoire.Imprisoned, Ch = Repertoire.Chained, A = Repertoire.Animal, Cr = Repertoire.Crippled;
}
