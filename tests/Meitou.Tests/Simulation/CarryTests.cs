using System.Numerics;
using System.Reflection;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Save;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using SimWorld = Meitou.Simulation.World;
using static Meitou.Tests.Bodies.BodyFixtures;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Carrying downed characters, rescue and looting (docs/game/carry-loot.md, docs/simulation.md "Carrying, rescue and looting").
/// </summary>
public class CarryTests
{
    /// <summary>
    /// The fixture's Greenlander, carriable like every base race but the Leviathan.
    /// </summary>
    static readonly RaceData Person = new() { StringId = "17-c", Name = "Greenlander", StatMultipliers = Human.StatMultipliers,
            Anatomy = Human.Anatomy, Carriable = true };

    /// <summary>
    /// Hand-made characters on open ground with the game's movement, body and carry systems (in the game's order).
    /// </summary>
    sealed class Rig : IDisposable
    {
        public SimWorld World { get; }
        public CarrySystem Carry { get; }
        readonly OpenGroundWalkability _walk = new(SyntheticTown.Ground);

        public Rig(int threads = 1, int minPartition = 16, FactionRelations? relations = null, ulong seed = 5, CarrySettings? settings = null,
                bool ai = false, bool crime = false)
        {
            var rels = relations ?? (crime ? TwoFactions() : null);
            Carry = new CarrySystem(BaseGame, BodyOptions.Default, 1, settings) { Relations = crime ? rels : relations };
            var systems = new List<ITickSystem> { new PlayerSystem(), new MovementSystem(new PathService(_walk, true)),
                    new BodySystem(BaseGame, BodyOptions.Default), Carry };

            // NPCs choose their goals (the rescue goals among them) only on a mind the AI runs.
            var data = new PopulationData { Db = new GameDatabase(), Sites = [], Factions = [], Relations = rels ?? FactionRelations.Build([]) };
            if (ai) systems.Insert(1, new AiSystem(data));
            if (crime)
            {
                var crimes = new CrimeSystem(rels!, new CrimeSettings { RecordLog = true });
                Carry.Crimes = crimes;
                systems.Add(new DialogueSystem(data));
                systems.Add(crimes);
            }
            World = new SimWorld(new WorldSettings { Seed = seed, Threads = threads, PublishSnapshots = false, MinPartitionSize = minPartition },
                    _walk, systems);
        }

        public CharacterId Add(float x, float z, bool player = true, int squad = 0, int faction = 0, float strength = 50, RaceData? race = null,
                CharacterTask task = CharacterTask.Idle, float yaw = 0, bool leader = false)
        {
            var stats = new CharacterStats();
            stats[StatsEnumerated.Strength] = strength;
            var cold = new CharacterCold
            {
                Name = "C" + World.Characters.HighWater, Race = race ?? Person, Stats = stats,
                        Medical = MedicalState.Create(race ?? Person, strength), Inventory = new Inventory(),
                IsPlayer = player, SquadId = squad, Faction = faction,
            };
            var hot = new CharacterHot { Position = new Vector3(x, 300, z), MaxSpeed = 40, WalkSpeed = 15, Task = (byte)task, Yaw = yaw };
            var id = World.Characters.Spawn(hot, cold, 0);
            var sq = World.Squads.Find(squad);
            if (sq is null)
                World.Squads.Add(sq = new Squad { Id = squad, TemplateId = "t", Faction = faction, HomeCentre = new Vector2(x, z),
                        HomeRadius = 100 });
            sq.Members.Add(id);
            if (leader || sq.Leader.IsNone) sq.Leader = id;
            return id;
        }

        public CharacterCold Cold(CharacterId id) => World.Characters.Cold(id.Slot)!;
        public MedicalState Body(CharacterId id) => Cold(id).Medical!;
        public ref readonly CharacterHot Hot(CharacterId id) => ref World.Characters.Previous[id.Slot];
        public CharacterTask Task(CharacterId id) => (CharacterTask)Hot(id).Task;
        public void Say(SimCommand c) => World.Commands.Enqueue(c);

        /// <summary>
        /// Orders a pick-up and runs until the lift is over; returns the ticks it took.
        /// </summary>
        public int PickUp(CharacterId carrier, CharacterId body, int max = 1500)
        {
            Say(new PickUpOrder([carrier], body) { Tick = World.Tick });
            for (int t = 1; t <= max; t++)
            {
                World.RunTick();
                if (Cold(carrier).Carrying == body && Task(carrier) != CharacterTask.PickUp) return t;
            }
            throw new Xunit.Sdk.XunitException("the pick-up did not finish");
        }

        public void Dispose() => World.Dispose();
    }

    static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    // ------------------------------------------------------------------ carrying

    [Fact]
    public void A_pick_up_walks_lifts_at_the_documented_clip_point_and_adds_the_carry_person_weight()
    {
        using var rig = new Rig();
        var carrier = rig.Add(1000, 2000, strength: 5);
        var body = rig.Add(1100, 2000, player: false, squad: 1, faction: 1);
        rig.Body(body).KnockOut(10000);
        rig.World.RunTicks(2);
        float unladen = rig.Hot(carrier).MaxSpeed;
        rig.Say(new PickUpOrder([carrier], body) { Tick = rig.World.Tick });
        long liftStart = -1, attached = -1;
        for (int t = 0; t < 1500 && rig.Task(carrier) == CharacterTask.PickUp || t == 0; t++)
        {
            rig.World.RunTick();
            if (liftStart < 0 && rig.Cold(carrier).LiftTime >= 0) liftStart = rig.World.Tick;
            if (attached < 0 && rig.Cold(carrier).Carrying == body) attached = rig.World.Tick;
        }

        Assert.True(liftStart > 0 && attached > 0, "it walked up and lifted");
        Assert.True(Flat(rig.Hot(carrier).Position, new Vector3(1000, 0, 2000)) > 70, "it walked to the body");

        // The clip is 1 s here: the body is attached once more than 0.4 of it has played (12 or 13 ticks of 1/30 s, by float rounding), the lift ends
        // at 0.95.
        Assert.InRange(attached - liftStart, 11, 13);
        Assert.Equal(CharacterTask.Idle, rig.Task(carrier));
        Assert.Equal(carrier, rig.Cold(body).CarriedBy);

        rig.World.RunTicks(2);

        Assert.Equal(rig.Hot(carrier).Position, rig.Hot(body).Position);

        // The load is carry person weight (30 in the base game) on top of an empty inventory: strength 5 carries 1.2 x 5 + 15 = 21 freely, so the
        // factor drops.
        var c = rig.Cold(carrier);
        float factor = Encumbrance.Factor(BaseGame, 0, true, 5, c.Medical!.StatMultiplier(StatsEnumerated.Strength));

        Assert.Equal((21 - 0.05f * 30) / (0.95f * 30), Encumbrance.Factor(BaseGame, 0, true, 5), 4);
        Assert.True(factor < 1);
        Assert.Equal(Speed.Run(Person, c.Stats!, c.Medical!, factor), rig.Hot(carrier).MaxSpeed, 3);
        Assert.True(rig.Hot(carrier).MaxSpeed < unladen);
    }

    [Fact]
    public void The_body_is_dropped_when_the_carrier_is_knocked_out_or_loses_its_left_arm()
    {
        using var rig = new Rig();
        var a = rig.Add(1000, 2000);
        var b = rig.Add(1400, 2000, squad: 2);
        var c = rig.Add(1800, 2000, squad: 3);
        var bodies = new[] { rig.Add(1010, 2000, false, 4, 1), rig.Add(1410, 2000, false, 5, 1), rig.Add(1810, 2000, false, 6, 1) };
        foreach (var body in bodies) rig.Body(body).KnockOut(10000);
        rig.World.RunTick();
        rig.PickUp(a, bodies[0]);
        rig.PickUp(b, bodies[1]);
        rig.PickUp(c, bodies[2]);
        rig.Body(a).KnockOut(100);                       // knocked out
        rig.Body(b).Parts[LArm].Limb = LimbState.Stump;   // the left arm cut off
        rig.Body(c).Parts[LArm].Flesh = -30;              // the left arm limp
        rig.World.RunTick();
        foreach (var (carrier, body) in new[] { (a, bodies[0]), (b, bodies[1]), (c, bodies[2]) })
        {
            Assert.True(rig.Cold(carrier).Carrying.IsNone);
            Assert.True(rig.Cold(body).CarriedBy.IsNone);
            Assert.True(Flat(rig.Hot(carrier).Position, rig.Hot(body).Position) < 0.01f, "dropped where the carrier stands");
        }
    }

    [Fact]
    public void A_squad_mate_lifted_awake_and_one_that_wakes_on_the_shoulder_stay_carried_until_put_down()
    {
        using var rig = new Rig();
        var a = rig.Add(1000, 2000);
        var awake = rig.Add(1050, 2000);
        var b = rig.Add(1400, 2000, squad: 2);
        var down = rig.Add(1450, 2000, squad: 2);
        rig.Body(down).KnockOut(10);
        rig.World.RunTick();
        rig.PickUp(a, awake);
        rig.PickUp(b, down);

        Assert.True(rig.Cold(awake).CarriedAwake);
        Assert.True(rig.Body(down).Incapacitated && !rig.Cold(down).CarriedAwake);

        for (int t = 0; t < 1500 && rig.Body(down).Incapacitated; t++) rig.World.RunTick();
        rig.World.RunTick();

        Assert.False(rig.Body(down).Incapacitated);
        Assert.Equal(b, rig.Cold(down).CarriedBy);
        Assert.True(rig.Cold(down).CarriedAwake, "rides on awake once it came round");
        Assert.Equal(a, rig.Cold(awake).CarriedBy);

        rig.Say(new PutDownOrder([a]) { Tick = rig.World.Tick });
        for (int t = 0; t < 100 && !rig.Cold(awake).CarriedBy.IsNone; t++) rig.World.RunTick();

        Assert.True(rig.Cold(awake).CarriedBy.IsNone);
        Assert.False(rig.Cold(awake).CarriedAwake);
        Assert.False(rig.Body(awake).Incapacitated, "a friendly put-down knocks no one out");
    }

    // ------------------------------------------------------------------ looting

    static ItemInstance Item(string record, int w, int h, int quantity = 1, bool stack = false) =>
        new() { Record = record, Name = record, Width = w, Height = h, Quantity = quantity, StackLimit = stack ? 99 : 1, UnitWeight = 1 };

    // Factions: 0 townsfolk (neutral), 1 the player (Nameless).
    static FactionRelations TwoFactions()
    {
        var table = FactionRelations.Build([new FactionData { Id = "townsfolk", Name = "townsfolk", DefaultRelation = 10 },
                new FactionData { Id = "Nameless", Name = "Nameless", DefaultRelation = 10 }]);
        table.PlayerFaction = 1;
        return table;
    }

    /// <summary>
    /// A player looter, a knocked-out townsman with three items, and a townsman 300 units away facing the looter or away from it. Returns the
    /// relation after the loot.
    /// </summary>
    static (float Relation, LootEntry Loot) LootScene(bool facing)
    {
        var relations = TwoFactions();
        using var rig = new Rig(relations: relations);
        var looter = rig.Add(1000, 2000, faction: 1);
        var victim = rig.Add(1100, 2000, player: false, squad: 1, faction: 0);

        // The witness stands at x 1400 and looks along -X (yaw -90 degrees) at the scene, or along +X away from it.
        rig.Add(1400, 2000, player: false, squad: 2, faction: 0, yaw: facing ? -MathF.PI / 2 : MathF.PI / 2);
        foreach (var r in new[] { "a", "b", "c" }) rig.Cold(victim).Inventory!.Add(Item(r, 1, 1));
        rig.Body(victim).KnockOut(10000);
        rig.World.RunTick();
        float before = relations.Get(0, 1);
        rig.Say(new LootOrder([looter], victim) { Tick = rig.World.Tick });
        for (int t = 0; t < 1000 && rig.Carry.Loots.Count == 0; t++) rig.World.RunTick();

        Assert.Equal(10, before);
        Assert.Equal(3, rig.Cold(looter).Inventory!.Items.Count);
        Assert.Empty(rig.Cold(victim).Inventory!.Items);
        Assert.Equal(CharacterTask.Idle, rig.Task(looter));

        return (relations.Get(0, 1), rig.Carry.Loots.Single());
    }

    [Fact]
    public void Looting_seen_by_a_member_of_the_victims_faction_is_a_theft_and_unseen_it_is_not()
    {
        var (seen, loot) = LootScene(facing: true);

        Assert.True(loot.Witnessed);
        Assert.Equal(3, loot.Taken);
        Assert.Equal(10, seen);   // looting moves no relation (the game has no such relation event)

        var (unseen, quiet) = LootScene(facing: false);

        Assert.False(quiet.Witnessed);
        Assert.Equal(10, unseen);
    }

    [Fact]
    public void Taking_a_death_item_from_a_knocked_out_body_butchers_it_and_the_items_lose_the_flag()
    {
        using var rig = new Rig();
        var looter = rig.Add(1000, 2000);
        var animal = rig.Add(1100, 2000, player: false, squad: 1, faction: 2);
        var meat = Item("meat", 1, 1, 3, stack: true);
        meat.Death = true;
        rig.Cold(animal).Inventory!.Add(meat);
        rig.Cold(looter).Inventory!.Add(new ItemInstance { Record = "meat", Name = "meat", Quantity = 2, StackLimit = 99, UnitWeight = 1 });
        rig.Body(animal).KnockOut(10000);
        rig.World.RunTick();
        rig.Say(new LootOrder([looter], animal) { Tick = rig.World.Tick });
        for (int t = 0; t < 1000 && rig.Carry.Loots.Count == 0; t++) rig.World.RunTick();

        Assert.Equal((true, DeathCause.Butchered), (rig.Body(animal).Dead, rig.Body(animal).Cause));
        Assert.Contains($"{rig.Cold(animal).Name} has been butchered", rig.World.TakeMessages());

        // The taken units are the looter's now, no longer death items.
        var held = rig.Cold(looter).Inventory!.Items;

        Assert.Equal((5, false), (held.Sum(i => i.Quantity), held.Any(i => i.Death)));
        Assert.Empty(rig.Cold(animal).Inventory!.Items);
    }

    [Fact]
    public void Dropping_a_death_item_from_open_loot_drops_it_on_the_ground_and_butchers_the_body()
    {
        using var rig = new Rig();
        var looter = rig.Add(1000, 2000);
        var animal = rig.Add(1010, 2000, player: false, squad: 1, faction: 2);
        var meat = Item("meat", 1, 1, 3, stack: true);
        meat.Death = true;
        rig.Cold(animal).Inventory!.Add(meat);
        rig.Body(animal).KnockOut(10000);
        rig.World.RunTick();
        rig.Say(new OpenLootOrder([looter], animal) { Tick = rig.World.Tick });
        for (int t = 0; t < 200 && rig.World.Player.OpenLoot != animal; t++) rig.World.RunTick();

        Assert.Equal(animal, rig.World.Player.OpenLoot);

        var token = new InventoryItemToken(0, meat.Record, meat.Section, meat.X, meat.Y, meat.Quantity, meat.Quality);
        rig.Say(new LiftItem(looter, ItemOwner.Of(animal), token, meat.Quantity) { Tick = rig.World.Tick });
        rig.World.RunTick();
        rig.Say(new DropHeld { Tick = rig.World.Tick });
        rig.World.RunTick();

        Assert.Equal((true, DeathCause.Butchered), (rig.Body(animal).Dead, rig.Body(animal).Cause));
        Assert.Contains($"{rig.Cold(animal).Name} has been butchered", rig.World.TakeMessages());
        Assert.Empty(rig.Cold(animal).Inventory!.Items);
        Assert.Null(rig.World.Player.Held);

        var dropped = Assert.Single(rig.World.GroundItems.All);
        Assert.Equal(("meat", 3, false), (dropped.Item.Record, dropped.Item.Quantity, dropped.Item.Death));
    }

    [Fact]
    public void Dropping_a_normal_item_from_open_loot_drops_it_on_the_ground_without_killing_the_body()
    {
        using var rig = new Rig();
        var looter = rig.Add(1000, 2000);
        var enemy = rig.Add(1010, 2000, player: false, squad: 1, faction: 2);
        var sword = Item("sword", 1, 1, 1);
        rig.Cold(enemy).Inventory!.Add(sword);
        rig.Body(enemy).KnockOut(10000);
        rig.World.RunTick();
        rig.Say(new OpenLootOrder([looter], enemy) { Tick = rig.World.Tick });
        for (int t = 0; t < 200 && rig.World.Player.OpenLoot != enemy; t++) rig.World.RunTick();

        var token = new InventoryItemToken(0, sword.Record, sword.Section, sword.X, sword.Y, sword.Quantity, sword.Quality);
        rig.Say(new LiftItem(looter, ItemOwner.Of(enemy), token, 1) { Tick = rig.World.Tick });
        rig.World.RunTick();
        rig.Say(new DropHeld { Tick = rig.World.Tick });
        rig.World.RunTick();

        Assert.False(rig.Body(enemy).Dead);
        Assert.Empty(rig.Cold(enemy).Inventory!.Items);
        Assert.Null(rig.World.Player.Held);

        var dropped = Assert.Single(rig.World.GroundItems.All);
        Assert.Equal("sword", dropped.Item.Record);
    }

    [Fact]
    public void Dropping_from_trader_stock_returns_the_item_instead_of_dropping_it()
    {
        using var rig = new Rig();
        var buyer = rig.Add(1000, 2000);
        var stock = new Inventory();
        var goods = Item("cup", 1, 1, 1);
        rig.World.Player.Held = new HeldItem
        {
            Item = goods,
            From = ItemOwner.Stock,
            Grid = stock,
            Section = "main",
            X = 0,
            Y = 0,
            Actor = buyer,
        };
        rig.Say(new DropHeld { Tick = rig.World.Tick });
        rig.World.RunTick();

        Assert.Empty(rig.World.GroundItems.All);
        Assert.Null(rig.World.Player.Held);
        Assert.Single(stock.Items, i => i.Record == "cup");
    }

    // ------------------------------------------------------------------ determinism

    /// <summary>
    /// A scripted game: player characters pick up, carry, put down and loot; one has the rescue job; an NPC squad rescues its leader; a carrier is
    /// knocked out mid-carry. Cut into one-slot partitions; pinned in <see cref="GoldenHashTests"/>.
    /// </summary>
    internal static List<ulong> Scripted(int threads)
    {
        var relations = TwoFactions();
        using var rig = new Rig(threads, minPartition: 1, relations: relations, seed: 21, ai: true);
        var p1 = rig.Add(1000, 2000, faction: 1, strength: 20);
        var p2 = rig.Add(1050, 2000, faction: 1);
        var p3 = rig.Add(1000, 2100, faction: 1);
        var down1 = rig.Add(1200, 2050, player: false, squad: 1, faction: 0);
        var down2 = rig.Add(1150, 1900, squad: 2, faction: 1);
        var down3 = rig.Add(900, 2200, squad: 3, faction: 1);
        var leader = rig.Add(1600, 2000, player: false, squad: 4, faction: 0, leader: true);
        var rescuer = rig.Add(1650, 2000, player: false, squad: 4, faction: 0, task: CharacterTask.Wander);

        // Its package lists goal 142 (Find and rescue leader, listed by a few retreat packages) for its Squad role;
        // a squad whose package does not list it leaves its leader lying.
        var rescue = new AiGoal(new AiTask("142", "Find and rescue leader", TaskType.FindAndRescueLeader, TaskPriority.NonUrgent,
                TaskTargetType.Specific, TaskEndEvent.Nothing), 0, 100, 1);
        var board = new Blackboard([new(0, new AiPackage { Id = "p", Name = "p", Roles = [[rescue], [], [], [], []] })]);
        board.Update();
        rig.World.Squads.Find(4)!.Ai = board;
        var witness = rig.Add(1700, 2050, player: false, squad: 4, faction: 0, task: CharacterTask.Idle, yaw: -MathF.PI / 2);   // facing the looting
        rig.Cold(witness).Role = (int)SquadRole.Squad2;   // its role's list is empty: it only watches
        foreach (var r in new[] { "a", "b", "c", "d" }) rig.Cold(down1).Inventory!.Add(Item(r, 2, 2));
        rig.Body(down1).KnockOut(10000);
        rig.Body(down2).KnockOut(3);
        rig.Body(down3).KnockOut(10000);
        rig.Body(leader).KnockOut(40);
        void Say(SimCommand c) => rig.Say(c);
        Say(new PickUpOrder([p1], down1) { Tick = 3 });
        Say(new RescueJobCommand([p3]) { Tick = 5 });
        Say(new LootOrder([p2], down1) { Tick = 10 });
        Say(new MoveOrder([p1], new Vector3(1300, 0, 2300)) { Tick = 200 });
        Say(new PutDownOrder([p1]) { Tick = 500 });
        Say(new LootOrder([p2], down1) { Tick = 600 });
        Say(new PickUpOrder([p2], down3) { Tick = 720 });
        var hashes = new List<ulong>();
        int ran = 0;
        var carried = new SortedSet<string>(StringComparer.Ordinal);
        foreach (int target in new[] { 4, 60, 150, 400, 700, 1000, 1500 })
        {
            for (; ran < target; ran++)
            {
                if (ran == 700) rig.Body(p3).KnockOut(5);   // a carrier goes down mid-carry
                rig.World.RunTick();
                foreach (var body in new[] { down1, down2, down3, leader })
                    if (!rig.Cold(body).CarriedBy.IsNone) carried.Add($"{body}<-{rig.Cold(body).CarriedBy}");
            }
            hashes.Add(rig.World.StateHash());
        }
        string happened = $"carried {string.Join(", ", carried)}; "
            + $"loots {string.Join(", ", rig.Carry.Loots.Select(l => $"{l.Taken}/{l.Left}{(l.Witnessed ? " seen" : "")}"))}; "
            + $"relation {relations.Get(0, 1)}";

        // The script lifts (p1 a townsman, p2 a downed mate, an NPC its leader; p3's rescue job finds no bed in this bedless world, so it lifts no
        // one), loots in sight of the townsfolk (the relation stays 10) and loots an emptied body.
        Assert.Equal("carried 3.0<-0.0, 5.0<-1.0, 6.0<-7.0; loots 4/0 seen, 0/0; relation 10", happened);

        return hashes;
    }

    [Fact]
    public void A_carried_body_that_came_round_is_put_down_unless_it_is_an_unchained_enemy_of_the_carrier()
    {
        // Goal 169's desire (FUN_1405a0710): 1 when the body is chained (+0x320) or the carrier does not regard it as an enemy (FUN_14079c950).
        var table = FactionRelations.Build([new FactionData { Id = "a", Name = "a", DefaultRelation = 50 },
                new FactionData { Id = "b", Name = "b", DefaultRelation = -50 }, new FactionData { Id = "c", Name = "c", DefaultRelation = 50 }]);
        var carry = new CarrySystem(BaseGame, BodyOptions.Default, 1) { Relations = table };
        CharacterCold Make(int faction, bool chained)
        {
            var c = new CharacterCold { Faction = faction, Inventory = new Inventory() };
            if (!chained) return c;
            var shackles = new ItemInstance { Record = "shackles", Name = "shackles",
                    Lock = new Meitou.Simulation.Locks.LockState { Locked = true, Level = 10, Hardness = 5 } };
            c.Inventory.Add(shackles);
            shackles.Section = "legs";
            return c;
        }

        using var world = new SimWorld(new WorldSettings { Threads = 1, PublishSnapshots = false }, new OpenGroundWalkability(SyntheticTown.Ground));
        Assert.False(carry.WakesIntoPutDown(world, 0, Make(0, false), 1, Make(1, false)));
        Assert.True(carry.WakesIntoPutDown(world, 0, Make(0, false), 1, Make(1, true)));
        Assert.True(carry.WakesIntoPutDown(world, 0, Make(0, false), 1, Make(2, true)));
        Assert.True(carry.WakesIntoPutDown(world, 0, Make(0, false), 1, Make(0, true)));
    }

    [Fact]
    public void Goal_169_puts_a_woken_body_down_only_for_a_carrier_whose_goal_lists_hold_it()
    {
        // The AI scores only the goals of its lists: a carrier whose package lacks 169 keeps the awake body on its shoulder; one whose package lists it
        // puts it down through its plan [69, 169] (FUN_1405a0710's desire; 69 the only provider of !47). The game's rule: Meitou's fix, which puts a
        // squad mate down under any package (World.WokenCarryFix), is off.
        foreach (bool listed in new[] { false, true })
        {
            using var rig = new Rig(1, minPartition: 1, seed: 21, ai: true);
            rig.World.WokenCarryFix = false;
            var carrier = rig.Add(1000, 2000, player: false, squad: 1, faction: 0, leader: true);
            var body = rig.Add(1050, 2000, player: false, squad: 1, faction: 0);
            var goal = new AiGoal(new AiTask("169", "Putting down", TaskType.PutDownCarriedDudeIfTheyCanWalk, TaskPriority.Urgent,
                    TaskTargetType.Self, TaskEndEvent.Nothing), 0, 24, 1);
            var board = new Blackboard([new(0, new AiPackage { Id = "p", Name = "p", Roles = [[], [], listed ? [goal] : [], [], []] })]);
            board.Update();
            rig.World.Squads.Find(1)!.Ai = board;
            rig.Body(body).KnockOut(10);
            rig.World.RunTick();
            rig.PickUp(carrier, body);

            for (int t = 0; t < 1500 && (rig.Body(body).Incapacitated || !rig.Cold(body).CarriedBy.IsNone); t++) rig.World.RunTick();

            Assert.False(rig.Body(body).Incapacitated);
            Assert.Equal(listed, rig.Cold(body).CarriedBy.IsNone);
        }
    }

    [Fact]
    public void Lifting_a_carrier_drops_their_carried_body_instead_of_forming_a_chain()
    {
        using var rig = new Rig(1, minPartition: 1, seed: 33);
        var a = rig.Add(1000, 2000, squad: 1);
        var b = rig.Add(1002, 2000, squad: 1);
        var c = rig.Add(1004, 2000, squad: 1);
        rig.Body(c).KnockOut(10000);
        rig.World.RunTick();

        rig.Say(new PickUpOrder([b], c) { Tick = rig.World.Tick });
        for (int t = 0; t < 20 && rig.Cold(b).LiftTime < 0; t++) rig.World.RunTick();
        rig.World.RunTicks(5);
        Assert.True(rig.Cold(b).Carrying.IsNone);

        // Start a lifting b while b is still mid-lift on c; b attaches c first, then a attaches b.
        rig.Say(new PickUpOrder([a], b) { Tick = rig.World.Tick });
        rig.World.RunTicks(80);

        Assert.Equal(b, rig.Cold(a).Carrying);
        Assert.True(rig.Cold(b).Carrying.IsNone, $"carry chain formed: a->{b}->{rig.Cold(b).Carrying}");
        Assert.True(rig.Cold(c).CarriedBy.IsNone, "c should have been dropped when b was lifted");
    }

    [Fact]
    public void KeepLinks_breaks_mutual_carry_cycle_and_carry_chain()
    {
        using (var rig = new Rig(1, minPartition: 1, seed: 35))
        {
            var a = rig.Add(1000, 2000, squad: 1);
            var b = rig.Add(1002, 2000, squad: 1);
            rig.World.RunTick();
            rig.Cold(a).Carrying = b;
            rig.Cold(b).CarriedBy = a;
            rig.Cold(b).Carrying = a;
            rig.Cold(a).CarriedBy = b;
            rig.World.RunTicks(2);

            Assert.True(rig.Cold(a).Carrying.IsNone && rig.Cold(a).CarriedBy.IsNone
                && rig.Cold(b).Carrying.IsNone && rig.Cold(b).CarriedBy.IsNone,
                $"cycle survived KeepLinks: a=({rig.Cold(a).Carrying}/{rig.Cold(a).CarriedBy}) b=({rig.Cold(b).Carrying}/{rig.Cold(b).CarriedBy})");
        }

        using (var rig = new Rig(1, minPartition: 1, seed: 37))
        {
            var a = rig.Add(1000, 2000, squad: 1);
            var b = rig.Add(1002, 2000, squad: 1);
            var c = rig.Add(1004, 2000, squad: 1);
            rig.World.RunTick();
            rig.Cold(a).Carrying = b;
            rig.Cold(b).CarriedBy = a;
            rig.Cold(b).Carrying = c;
            rig.Cold(c).CarriedBy = b;
            rig.World.RunTicks(2);

            Assert.Equal(b, rig.Cold(a).Carrying);
            Assert.Equal(a, rig.Cold(b).CarriedBy);
            Assert.True(rig.Cold(b).Carrying.IsNone && rig.Cold(c).CarriedBy.IsNone,
                $"chain survived KeepLinks: b.Carrying={rig.Cold(b).Carrying}, c.CarriedBy={rig.Cold(c).CarriedBy}");
        }
    }

    // ------------------------------------------------------------------ carry graph guards

    static void LinkPair(Rig rig, CharacterId carrier, CharacterId body)
    {
        rig.Cold(carrier).Carrying = body;
        rig.Cold(body).CarriedBy = carrier;
    }

    /// <summary>
    /// All permutations of <c>0..count-1</c>, for placing logical characters into different slots.
    /// </summary>
    static IEnumerable<int[]> Permutations(int count)
    {
        if (count == 0)
        {
            yield return [];
            yield break;
        }
        foreach (int[] rest in Permutations(count - 1))
            for (int i = 0; i < count; i++)
            {
                var next = new int[count];
                Array.Copy(rest, 0, next, 0, i);
                next[i] = count - 1;
                Array.Copy(rest, i, next, i + 1, count - 1 - i);
                yield return next;
            }
    }

    /// <summary>
    /// Asserts every link among <paramref name="ids"/> is mutual between <c>Carrying</c> and <c>CarriedBy</c>, matches its column flags, has no
    /// self-link, and has no chain (a carried character carries nobody, a carrier is carried by nobody — so no cycles either).
    /// </summary>
    static void AssertConsistentUnchained(Rig rig, params CharacterId[] ids)
    {
        var table = rig.World.Characters;
        foreach (var id in ids)
        {
            var c = rig.Cold(id);
            Assert.Equal(!c.Carrying.IsNone, table.Has(ColdColumn.Carrying, id.Slot));
            Assert.Equal(!c.CarriedBy.IsNone, table.Has(ColdColumn.Carried, id.Slot));

            if (!c.CarriedBy.IsNone)
            {
                Assert.True(table.TryResolveNext(c.CarriedBy, out int carrier) && carrier != id.Slot);
                Assert.Equal(id, table.Cold(carrier)!.Carrying);
                Assert.True(c.Carrying.IsNone, $"chain/cycle: slot {id.Slot} is carried by {c.CarriedBy} and carries {c.Carrying}");
            }

            if (!c.Carrying.IsNone)
            {
                Assert.True(table.TryResolveNext(c.Carrying, out int body) && body != id.Slot);
                Assert.Equal(id, table.Cold(body)!.CarriedBy);
                Assert.True(c.CarriedBy.IsNone, $"chain/cycle: carrier slot {id.Slot} is itself carried by {c.CarriedBy}");
            }
        }
    }

    [Fact]
    public void KeepLinks_keeps_outer_carrier_when_carried_body_also_has_a_stale_carrying_pointer()
    {
        // x -> i -> b (x carries i, i carries b) plus stale b.Carrying == i: x -> i must survive, i -> b breaks, i never teleports to b.
        foreach (int[] perm in Permutations(3))
        {
            using var rig = new Rig(1, minPartition: 1, seed: 43);
            float[] xs = [1000, 1500, 2000];
            var byLabel = new CharacterId[3];
            for (int slot = 0; slot < 3; slot++) byLabel[perm[slot]] = rig.Add(xs[slot], 2000, player: false, squad: 1);
            var x = byLabel[0];
            var i = byLabel[1];
            var b = byLabel[2];
            rig.World.RunTick();

            LinkPair(rig, x, i);
            LinkPair(rig, i, b);
            rig.Cold(b).Carrying = i;   // stale: i is carried by x, not by b
            Vector3 bStart = rig.Hot(b).Position;

            rig.World.RunTicks(2);

            Assert.Equal(i, rig.Cold(x).Carrying);
            Assert.Equal(x, rig.Cold(i).CarriedBy);
            Assert.True(rig.Cold(i).Carrying.IsNone, "carried i kept carrying b");
            Assert.True(rig.Cold(b).Carrying.IsNone && rig.Cold(b).CarriedBy.IsNone, "b kept a stale link");
            Assert.True(Flat(rig.Hot(i).Position, rig.Hot(x).Position) < 0.01f, "i is not on x");
            Assert.True(Flat(rig.Hot(i).Position, bStart) > 100f, "i was teleported toward b");
            AssertConsistentUnchained(rig, x, i, b);
        }

        // Only stale b.Carrying == i with no i -> b link at all:
        using (var rig = new Rig(1, minPartition: 1, seed: 44))
        {
            var x = rig.Add(1000, 2000, player: false, squad: 1);
            var i = rig.Add(1004, 2000, player: false, squad: 1);
            var b = rig.Add(1200, 2000, player: false, squad: 1);
            rig.World.RunTick();

            LinkPair(rig, x, i);
            rig.Cold(b).Carrying = i;   // one-sided stale handle
            rig.World.RunTicks(2);

            Assert.Equal(i, rig.Cold(x).Carrying);
            Assert.Equal(x, rig.Cold(i).CarriedBy);
            Assert.True(rig.Cold(b).Carrying.IsNone);
            AssertConsistentUnchained(rig, x, i, b);
        }
    }

    [Fact]
    public void KeepLinks_breaks_a_self_loop_cleanly_without_ending_tasks_or_moving_the_character()
    {
        using var rig = new Rig(1, minPartition: 1, seed: 45);
        var i = rig.Add(1000, 2000, player: false, squad: 1);
        rig.World.RunTick();
        var cold = rig.Cold(i);
        cold.Carrying = i;
        cold.CarriedBy = i;
        cold.CarriedAwake = true;
        cold.CarriedByConsent = true;
        Vector3 start = rig.World.Characters.Next[i.Slot].Position;
        int claims = rig.Carry.ClaimChanges;

        rig.World.RunTicks(3);

        Assert.True(cold.Carrying.IsNone && cold.CarriedBy.IsNone);
        Assert.False(cold.CarriedAwake || cold.CarriedByConsent);
        Assert.Equal((byte)CharacterTask.Idle, rig.World.Characters.Next[i.Slot].Task);
        Assert.Equal(claims, rig.Carry.ClaimChanges);
        Assert.Equal(start, rig.World.Characters.Next[i.Slot].Position);
        AssertConsistentUnchained(rig, i);
    }

    [Fact]
    public void KeepLinks_breaks_2_cycles_and_3_cycles_in_all_slot_orders()
    {
        foreach (bool swap in new[] { false, true })
        {
            using var rig = new Rig(1, minPartition: 1, seed: 46);
            var first = rig.Add(swap ? 1200 : 1000, 2000, player: false, squad: 1);
            var second = rig.Add(swap ? 1000 : 1200, 2000, player: false, squad: 1);
            var a = swap ? second : first;
            var b = swap ? first : second;
            rig.World.RunTick();

            LinkPair(rig, a, b);
            LinkPair(rig, b, a);
            rig.World.RunTicks(2);

            Assert.True(rig.Cold(a).Carrying.IsNone && rig.Cold(a).CarriedBy.IsNone);
            Assert.True(rig.Cold(b).Carrying.IsNone && rig.Cold(b).CarriedBy.IsNone);
            AssertConsistentUnchained(rig, a, b);
        }

        foreach (int[] perm in Permutations(3))
        {
            using var rig = new Rig(1, minPartition: 1, seed: 47);
            var labels = new CharacterId[3];
            for (int slot = 0; slot < 3; slot++) labels[perm[slot]] = rig.Add(1000 + 50 * slot, 2000, player: false, squad: 1);
            var a = labels[0];
            var b = labels[1];
            var c = labels[2];
            rig.World.RunTick();

            LinkPair(rig, a, b);
            LinkPair(rig, b, c);
            LinkPair(rig, c, a);
            rig.World.RunTicks(2);

            AssertConsistentUnchained(rig, a, b, c);
            Assert.True(rig.Cold(a).Carrying.IsNone && rig.Cold(b).Carrying.IsNone && rig.Cold(c).Carrying.IsNone,
                "3-cycle kept an edge instead of breaking its cycle links");
        }
    }

    [Fact]
    public void KeepLinks_unchains_4_chains_to_their_root_in_all_24_slot_orders()
    {
        foreach (int[] perm in Permutations(4))
        {
            using var rig = new Rig(1, minPartition: 1, seed: 48);
            var labels = new CharacterId[4];
            for (int slot = 0; slot < 4; slot++) labels[perm[slot]] = rig.Add(1000 + 50 * slot, 2000, player: false, squad: 1);
            var a = labels[0];
            var b = labels[1];
            var c = labels[2];
            var d = labels[3];
            rig.World.RunTick();

            LinkPair(rig, a, b);
            LinkPair(rig, b, c);
            LinkPair(rig, c, d);
            rig.World.RunTicks(2);

            AssertConsistentUnchained(rig, a, b, c, d);
            Assert.Equal(b, rig.Cold(a).Carrying);
            Assert.Equal(a, rig.Cold(b).CarriedBy);
            Assert.True(rig.Cold(a).CarriedBy.IsNone && rig.Cold(b).Carrying.IsNone);
            Assert.True(rig.Cold(c).CarriedBy.IsNone && rig.Cold(c).Carrying.IsNone && rig.Cold(d).CarriedBy.IsNone);
        }
    }

    [Fact]
    public void KeepLinks_handles_chains_with_incapacitated_heads_and_non_chain_outer_carriers_in_any_slot_order()
    {
        foreach (int[] perm in Permutations(3))
        {
            using var rig = new Rig(1, minPartition: 1, seed: 49);
            var labels = new CharacterId[3];
            for (int slot = 0; slot < 3; slot++) labels[perm[slot]] = rig.Add(1000 + 50 * slot, 2000, player: false, squad: 1);
            var h = labels[0];
            var a = labels[1];
            var b = labels[2];
            rig.World.RunTick();

            LinkPair(rig, h, a);
            LinkPair(rig, a, b);
            rig.Body(h).KnockOut(10000);   // incapacitated chain head
            rig.World.RunTicks(2);

            AssertConsistentUnchained(rig, h, a, b);
            Assert.True(rig.Cold(h).Carrying.IsNone, "incapacitated head still carrying");
            Assert.True(rig.Cold(a).CarriedBy.IsNone, "incapacitated head kept its body");
            Assert.True(rig.Cold(a).Carrying.IsNone && rig.Cold(b).CarriedBy.IsNone, "middle of chain kept carrying after head went down");
        }

        foreach (int[] perm in Permutations(3))
        {
            using var rig = new Rig(1, minPartition: 1, seed: 50);
            var labels = new CharacterId[3];
            for (int slot = 0; slot < 3; slot++) labels[perm[slot]] = rig.Add(1000 + 50 * slot, 2000, player: false, squad: 1);
            var x = labels[0];
            var i = labels[1];
            var b = labels[2];
            rig.World.RunTick();

            // x (not carried by anyone, not a chain) carries i, and i also carries b: keep x -> i and break i -> b.
            LinkPair(rig, x, i);
            LinkPair(rig, i, b);
            rig.World.RunTicks(2);

            AssertConsistentUnchained(rig, x, i, b);
            Assert.Equal(i, rig.Cold(x).Carrying);
            Assert.Equal(x, rig.Cold(i).CarriedBy);
            Assert.True(rig.Cold(i).Carrying.IsNone && rig.Cold(b).CarriedBy.IsNone);
        }
    }

    [Fact]
    public void Relink_refuses_self_links_and_chains_in_either_order_and_slot_layout()
    {
        using (var rig = new Rig(1, minPartition: 1, seed: 51))
        {
            var a = rig.Add(1000, 2000, player: false, squad: 1);
            rig.Carry.Relink(rig.World, a.Slot, a.Slot);
            Assert.True(rig.Cold(a).Carrying.IsNone && rig.Cold(a).CarriedBy.IsNone, "Relink formed a self-link");
        }

        foreach (int[] perm in Permutations(3))
        {
            using (var rig = new Rig(1, minPartition: 1, seed: 52))
            {
                var labels = new CharacterId[3];
                for (int slot = 0; slot < 3; slot++) labels[perm[slot]] = rig.Add(1000 + 50 * slot, 2000, player: false, squad: 1);
                var a = labels[0];
                var b = labels[1];
                var c = labels[2];

                // !cold.Carrying.IsNone on carrier: carrier already carries c, so it is not linked to b.
                LinkPair(rig, a, c);
                rig.Carry.Relink(rig.World, a.Slot, b.Slot);
                Assert.Equal(c, rig.Cold(a).Carrying);
                Assert.True(rig.Cold(b).CarriedBy.IsNone);
                AssertConsistentUnchained(rig, a, b, c);
            }

            using (var rig = new Rig(1, minPartition: 1, seed: 53))
            {
                var labels = new CharacterId[3];
                for (int slot = 0; slot < 3; slot++) labels[perm[slot]] = rig.Add(1000 + 50 * slot, 2000, player: false, squad: 1);
                var a = labels[0];
                var b = labels[1];
                var c = labels[2];

                // !bc.Carrying.IsNone on body: body already carries c, so it is not linked to a.
                LinkPair(rig, b, c);
                rig.Carry.Relink(rig.World, a.Slot, b.Slot);
                Assert.True(rig.Cold(a).Carrying.IsNone && rig.Cold(a).CarriedBy.IsNone);
                Assert.True(rig.Cold(b).CarriedBy.IsNone);
                Assert.Equal(c, rig.Cold(b).Carrying);
                AssertConsistentUnchained(rig, a, b, c);
            }

            using (var rig = new Rig(1, minPartition: 1, seed: 54))
            {
                var labels = new CharacterId[3];
                for (int slot = 0; slot < 3; slot++) labels[perm[slot]] = rig.Add(1000 + 50 * slot, 2000, player: false, squad: 1);
                var a = labels[0];
                var b = labels[1];
                var c = labels[2];

                // Legacy saved chain candidate order: both call orders leave a non-chained, consistent graph.
                rig.Carry.Relink(rig.World, a.Slot, b.Slot);
                rig.Carry.Relink(rig.World, b.Slot, c.Slot);
                AssertConsistentUnchained(rig, a, b, c);
                rig.World.RunTicks(2);
                AssertConsistentUnchained(rig, a, b, c);
            }

            using (var rig = new Rig(1, minPartition: 1, seed: 55))
            {
                var labels = new CharacterId[3];
                for (int slot = 0; slot < 3; slot++) labels[perm[slot]] = rig.Add(1000 + 50 * slot, 2000, player: false, squad: 1);
                var a = labels[0];
                var b = labels[1];
                var c = labels[2];

                rig.Carry.Relink(rig.World, b.Slot, c.Slot);
                rig.Carry.Relink(rig.World, a.Slot, b.Slot);
                AssertConsistentUnchained(rig, a, b, c);
                rig.World.RunTicks(2);
                AssertConsistentUnchained(rig, a, b, c);
            }
        }
    }

    /// <summary>
    /// A saved link record for <paramref name="slot"/> with a unique non-null character save handle <paramref name="handleId"/>.
    /// </summary>
    static SavedCharacterLink SavedCarry(int slot, int handleId, int partnerHandleId, bool isCarrier)
    {
        var source = new SaveCharacter(
            new SavePlatoon(new FcsRecord { Type = (int)FcsRecordType.Platoon, StringId = "platoon" }, null), new FcsInstance())
        {
            GameState = new FcsRecord(),
        };
        source.Handle = new Hand(1, 1, 1, handleId, handleId + 50);
        return new SavedCharacterLink
        {
            Source = source,
            PlatoonName = "platoon",
            Slot = slot,
            CarryPartner = partnerHandleId >= 0 ? new Hand(1, 1, 1, partnerHandleId, partnerHandleId + 50) : Hand.Null,
            CarryIsCarrier = isCarrier,
        };
    }

    [Fact]
    public void RestoreSavedLinks_restores_legacy_save_chains_canonically_and_mutual_links()
    {
        // Legacy chain save: x's record says x carries i; i's record says i carries b (no reciprocal pointers on i or b).
        foreach (int[] perm in Permutations(3))
        {
            using var rig = new Rig(1, minPartition: 1, seed: 56);
            var labels = new CharacterId[3];
            for (int slot = 0; slot < 3; slot++) labels[perm[slot]] = rig.Add(1000 + 50 * slot, 2000, player: false, squad: 10, faction: 2);
            var x = labels[0];
            var i = labels[1];
            var b = labels[2];

            // Handles: x=101, i=102, b=103 regardless of slots.
            rig.Cold(x).Save = SavedCarry(x.Slot, 101, 102, isCarrier: true);
            rig.Cold(i).Save = SavedCarry(i.Slot, 102, 103, isCarrier: true);
            rig.Cold(b).Save = SavedCarry(b.Slot, 103, -1, isCarrier: false);

            rig.Carry.RestoreSavedLinks(rig.World);

            Assert.Equal(i, rig.Cold(x).Carrying);
            Assert.Equal(x, rig.Cold(i).CarriedBy);
            Assert.True(rig.Cold(i).Carrying.IsNone && rig.Cold(b).CarriedBy.IsNone && rig.Cold(b).Carrying.IsNone,
                $"legacy saved chain survivor depended on slot order {string.Join(",", perm)}");
            AssertConsistentUnchained(rig, x, i, b);
        }

        // Ordinary mutual saved pair still links in both slot orders.
        foreach (bool swap in new[] { false, true })
        {
            using var rig = new Rig(1, minPartition: 1, seed: 57);
            var p1 = rig.Add(swap ? 1100 : 1000, 2000, player: false, squad: 11, faction: 2);
            var p2 = rig.Add(swap ? 1000 : 1100, 2000, player: false, squad: 11, faction: 2);
            var carrier = swap ? p2 : p1;
            var body = swap ? p1 : p2;
            rig.Cold(carrier).Save = SavedCarry(carrier.Slot, 201, 202, isCarrier: true);
            rig.Cold(body).Save = SavedCarry(body.Slot, 202, 201, isCarrier: false);

            rig.Carry.RestoreSavedLinks(rig.World);

            Assert.Equal(body, rig.Cold(carrier).Carrying);
            Assert.Equal(carrier, rig.Cold(body).CarriedBy);
            AssertConsistentUnchained(rig, carrier, body);
        }
    }

    static void InvokeLiftForTest(Rig rig, CharacterId lifter, float liftTime, float dt)
    {
        rig.Cold(lifter).LiftTime = liftTime;
        var method = typeof(CarrySystem).GetMethod("Lift", BindingFlags.Instance | BindingFlags.NonPublic)!;
        method.Invoke(rig.Carry, [rig.World, rig.World.Characters, lifter.Slot, dt]);
    }

    [Fact]
    public void Lift_clears_stale_or_resolvable_body_carrying_immediately_before_KeepLinks()
    {
        // Unresolvable stale handle on body.Carrying: Lift itself must clear it, not rely on a later KeepLinks in the same tick.
        using (var rig = new Rig(1, minPartition: 1, seed: 58))
        {
            var lifter = rig.Add(1000, 2000, player: true, squad: 1, faction: 1);
            var victim = rig.Add(1002, 2000, player: false, squad: 2, faction: 2);
            rig.Body(victim).KnockOut(10000);
            rig.World.RunTick();

            Assert.True(rig.Carry.BeginPickUp(rig.World, lifter.Slot, victim));
            var vc = rig.Cold(victim);
            vc.Carrying = new CharacterId(60, 7);   // slot far beyond HighWater: TryResolveNext fails

            InvokeLiftForTest(rig, lifter, 0.45f, 0.01f);

            Assert.True(vc.Carrying.IsNone, "unresolvable body.Carrying survived across Lift");
            Assert.False(rig.World.Characters.Has(ColdColumn.Carrying, victim.Slot), "Carrying column flag still set");
            Assert.Equal(victim, rig.Cold(lifter).Carrying);
            Assert.Equal(lifter, vc.CarriedBy);
            AssertConsistentUnchained(rig, lifter, victim);
        }

        // Resolvable carried body on the lifted body: dropped in Lift before Link returns.
        using (var rig = new Rig(1, minPartition: 1, seed: 59))
        {
            var lifter = rig.Add(1000, 2000, player: true, squad: 1, faction: 1);
            var victim = rig.Add(1002, 2000, player: false, squad: 2, faction: 2);
            var carried = rig.Add(1004, 2000, player: false, squad: 3, faction: 2);
            rig.Body(victim).KnockOut(10000);
            rig.Body(carried).KnockOut(10000);
            rig.World.RunTick();

            LinkPair(rig, victim, carried);
            Assert.True(rig.Carry.BeginPickUp(rig.World, lifter.Slot, victim));

            InvokeLiftForTest(rig, lifter, 0.45f, 0.01f);

            Assert.True(rig.Cold(victim).Carrying.IsNone && rig.Cold(carried).CarriedBy.IsNone);
            Assert.False(rig.World.Characters.Has(ColdColumn.Carrying, victim.Slot));
            Assert.Equal(victim, rig.Cold(lifter).Carrying);
            Assert.Equal(lifter, rig.Cold(victim).CarriedBy);
            AssertConsistentUnchained(rig, lifter, victim, carried);
        }

        // Self-carrying body handle (body.Carrying == body, body.CarriedBy == body) during a snatching lift: cleared once and relinked cleanly.
        using (var rig = new Rig(1, minPartition: 1, seed: 60))
        {
            var lifter = rig.Add(1000, 2000, player: true, squad: 1, faction: 1);
            var victim = rig.Add(1002, 2000, player: false, squad: 2, faction: 2);
            rig.Body(victim).KnockOut(10000);
            rig.World.RunTick();

            Assert.True(rig.Carry.BeginPickUp(rig.World, lifter.Slot, victim));
            var vc = rig.Cold(victim);
            vc.Carrying = victim;
            vc.CarriedBy = victim;
            rig.Cold(lifter).Snatching = true;

            InvokeLiftForTest(rig, lifter, 0.45f, 0.01f);

            Assert.True(vc.Carrying.IsNone);
            Assert.Equal(victim, rig.Cold(lifter).Carrying);
            Assert.Equal(lifter, vc.CarriedBy);
            AssertConsistentUnchained(rig, lifter, victim);
        }
    }

    [Fact]
    public void Simultaneous_mutual_pick_up_orders_form_no_cycle_or_chain_in_either_order()
    {
        foreach (bool swapSlots in new[] { false, true })
        foreach (bool reverseCommands in new[] { false, true })
        {
            using var rig = new Rig(1, minPartition: 1, seed: 61);
            var first = rig.Add(swapSlots ? 1002 : 1000, 2000, player: true, squad: 1, faction: 1);
            var second = rig.Add(swapSlots ? 1000 : 1002, 2000, player: true, squad: 1, faction: 1);
            var a = swapSlots ? second : first;
            var b = swapSlots ? first : second;
            rig.World.RunTick();

            var ab = new PickUpOrder([a], b) { Tick = rig.World.Tick };
            var ba = new PickUpOrder([b], a) { Tick = rig.World.Tick };
            rig.Say(reverseCommands ? ba : ab);
            rig.Say(reverseCommands ? ab : ba);
            rig.World.RunTicks(200);

            AssertConsistentUnchained(rig, a, b);
            Assert.True(rig.Cold(a).Carrying == b || rig.Cold(b).Carrying == a, "no pick-up completed between the two mates");
        }
    }

    [Fact]
    public void Admin_pick_up_lifts_a_carrier_and_drops_what_it_carried_without_a_chain()
    {
        using var rig = new Rig(1, minPartition: 1, seed: 62);
        var a = rig.Add(1000, 2000, player: true, squad: 1, faction: 0);
        var b = rig.Add(1003, 2000, player: true, squad: 2, faction: 2);   // another faction's player carrier: only Admin lifts it
        var c = rig.Add(1006, 2000, player: false, squad: 3, faction: 2);
        rig.Body(c).KnockOut(10000);
        rig.World.RunTick();

        rig.PickUp(b, c);
        Assert.Equal(c, rig.Cold(b).Carrying);

        rig.Say(new PickUpOrder([a], b) { Tick = rig.World.Tick, Admin = true });
        for (int t = 0; t < 500 && (rig.Cold(a).Carrying != b || rig.Task(a) == CharacterTask.PickUp); t++) rig.World.RunTick();

        Assert.Equal(b, rig.Cold(a).Carrying);
        Assert.Equal(a, rig.Cold(b).CarriedBy);
        Assert.True(rig.Cold(b).Carrying.IsNone, "AdminLift left a chain on the lifted carrier");
        Assert.True(rig.Cold(c).CarriedBy.IsNone, "previous body stayed on the lifted carrier");
        Assert.False(rig.Cold(a).AdminLift);
        AssertConsistentUnchained(rig, a, b, c);
    }

    // ------------------------------------------------------------------ kidnap lift guards

    sealed class KidnapOutcome
    {
        public CharacterId Lifter;
        public CharacterId Victim;
        public CharacterId Spare;
        public bool SawTempEnemy;
        public bool SawPendingCrime;
        public bool SawCrimeLog;
        public bool SawKidnapCrimeLog;
        public bool SawAlarm;
        public bool SawIntruderMemory;
        public bool MemoryClean;
        public float XpBefore;
        public float XpAfter;
        public float RecentlyWanted;
        public bool VictimKidnapFlag;
        public bool VictimIncapacitated;
        public HeldState VictimHeld;
        public bool LifterKidnapping;
        public CharacterId LifterCarryTarget;
        public float LifterLiftTime;
        public bool LifterRunningNull;
        public int LifterOrders;
        public CharacterTask LifterTask;
        public CharacterId LifterCarrying;
        public CharacterId LifterCarriedBy;
        public CharacterId VictimCarriedBy;
    }

    /// <summary>
    /// A kidnap lift arriving with <c>Kidnapping = true</c> and <c>LiftTime = 0</c> (<c>before == 0</c>): <paramref name="branch"/> is "none" for a
    /// fit lifter, else one of "incapacitated", "arm", "carried", "carrying". The sleeper victim is statted so the roll is a certain hit (KO) when
    /// <paramref name="kidnapHits"/> or a certain miss when false.
    /// </summary>
    static KidnapOutcome RunKidnapAttempt(string branch, bool kidnapHits)
    {
        using var rig = new Rig(1, minPartition: 1, seed: 63, crime: true);
        var lifter = rig.Add(1000, 2000, player: true, squad: 1, faction: 1);
        var victim = rig.Add(1002, 2000, player: false, squad: 2, faction: 0);
        var spare = rig.Add(1006, 2000, player: true, squad: 1, faction: 1);
        var talk = rig.World.SystemOf<DialogueSystem>()!;
        var crimes = rig.World.SystemOf<CrimeSystem>()!;
        int victimSquad = rig.Cold(victim).SquadId;

        var ls = rig.Cold(lifter).Stats!;
        ls[StatsEnumerated.Assassination] = 60;
        var vs = rig.Cold(victim).Stats!;
        vs[StatsEnumerated.Strength] = kidnapHits ? 1 : 100;
        vs[StatsEnumerated.Assassination] = 0;
        vs[StatsEnumerated.Thieving] = 0;
        vs[StatsEnumerated.MeleeDefence] = 0;
        rig.Cold(victim).InSomething = HeldState.Bed;
        rig.Cold(victim).StatusTown = CampaignTown.OfSite(3);
        rig.World.RunTick();
        Assert.Equal(HeldState.Bed, rig.Cold(victim).InSomething);
        Assert.True(CarrySystem.CanBeKidnapped(rig.World.Characters, victim.Slot), "sleeper setup is not kidnap-eligible");

        Assert.True(rig.Carry.BeginPickUp(rig.World, lifter.Slot, victim, kidnap: true));
        Assert.True(rig.Cold(lifter).Running is { Row: TaskType.KidnapOrder }, "kidnap lift did not run row KidnapOrder");

        switch (branch)
        {
            case "incapacitated":
                rig.Body(lifter).KnockOut(10000);
                break;
            case "arm":
                rig.Body(lifter).Parts[LArm].Flesh = -30;
                break;
            case "carried":
                LinkPair(rig, spare, lifter);
                break;
            case "carrying":
                LinkPair(rig, lifter, spare);
                break;
        }

        var lc = rig.Cold(lifter);
        lc.LiftTime = 0;
        lc.Kidnapping = true;
        float xpBefore = ls.Stored(StatsEnumerated.Assassination);

        // Step Lift itself in serial phase so Decisions/Schedule never end the task before Lift runs.
        var o = new KidnapOutcome { Lifter = lifter, Victim = victim, Spare = spare, XpBefore = xpBefore };
        for (int step = 0; step < 40; step++)
        {
            InvokeLiftForTest(rig, lifter, step == 0 ? 0f : lc.LiftTime, 0.05f);
            o.SawTempEnemy |= talk.Memory.HasShort(rig.World, victimSquad, lifter, MemoryTag.TempEnemy);
            o.SawPendingCrime |= lc.Pending is not null;
            o.SawCrimeLog |= crimes.Log.Count > 0;
            o.SawKidnapCrimeLog |= crimes.Log.Any(e => e.Code == CrimeCode.Kidnapping);
            o.SawAlarm |= crimes.Alarms.Count > 0;
            o.SawIntruderMemory |= talk.Memory.Find(rig.World, victimSquad, lifter) is { } entry
                && (entry.Long & (1u << MemoryTag.Intruder)) != 0;
            if (rig.World.Characters.Next[lifter.Slot].Task != (byte)CharacterTask.PickUp) break;
        }

        var memory = talk.Memory.Find(rig.World, victimSquad, lifter);
        o.MemoryClean = memory is null || memory.Short == 0 && memory.Long == 0;
        o.XpAfter = ls.Stored(StatsEnumerated.Assassination);
        o.RecentlyWanted = lc.RecentlyWanted;
        o.VictimKidnapFlag = rig.Cold(victim).KidnapVictim;
        o.VictimIncapacitated = rig.Body(victim).Incapacitated;
        o.VictimHeld = rig.Cold(victim).InSomething;
        o.LifterKidnapping = lc.Kidnapping;
        o.LifterCarryTarget = lc.CarryTarget;
        o.LifterLiftTime = lc.LiftTime;
        o.LifterRunningNull = lc.Running is null;
        o.LifterOrders = lc.OrderQueue.Count;
        o.LifterTask = (CharacterTask)rig.World.Characters.Next[lifter.Slot].Task;
        o.LifterCarrying = lc.Carrying;
        o.LifterCarriedBy = lc.CarriedBy;
        o.VictimCarriedBy = rig.Cold(victim).CarriedBy;
        AssertConsistentUnchained(rig, lifter, victim, spare);
        return o;
    }

    [Theory]
    [InlineData("incapacitated", true)]
    [InlineData("incapacitated", false)]
    [InlineData("arm", true)]
    [InlineData("arm", false)]
    [InlineData("carried", true)]
    [InlineData("carried", false)]
    [InlineData("carrying", true)]
    [InlineData("carrying", false)]
    public void Aborted_kidnap_lift_does_not_roll_or_leave_kidnap_side_effects(string branch, bool kidnapHits)
    {
        var o = RunKidnapAttempt(branch, kidnapHits);

        Assert.False(o.LifterKidnapping, "Kidnapping flag still set after abort");
        Assert.True(o.LifterCarryTarget.IsNone, "CarryTarget not cleared");
        Assert.True(o.LifterLiftTime < 0, "LiftTime not reset");
        Assert.True(o.LifterRunningNull && o.LifterTask != CharacterTask.PickUp, "pick-up task still running after abort");
        Assert.Equal(0, o.LifterOrders);
        Assert.NotEqual(o.Victim, o.LifterCarrying);
        Assert.Equal(CharacterId.None, o.VictimCarriedBy);

        // None of Kidnap's effects on either a hit or a miss:
        Assert.False(o.SawTempEnemy, "TEMP_ENEMY tagged on victim's squad");
        Assert.False(o.SawPendingCrime || o.SawCrimeLog, "crime booked or logged");
        Assert.False(o.SawAlarm, "town alarm raised");
        Assert.False(o.SawIntruderMemory, "intruder remembered");
        Assert.True(o.MemoryClean, "victim's squad memory holds tags on lifter");
        Assert.False(o.VictimKidnapFlag, "kidnap victim status flag set");
        Assert.False(o.VictimIncapacitated, "victim knocked out by roll");
        Assert.Equal(HeldState.Bed, o.VictimHeld);
        Assert.Equal(0f, o.RecentlyWanted);
        Assert.Equal(o.XpBefore, o.XpAfter);   // no assassination XP

        if (branch == "carried") Assert.False(o.LifterCarriedBy.IsNone, "existing carrier dropped");
        if (branch == "carrying") Assert.Equal(o.Spare, o.LifterCarrying);
    }

    [Fact]
    public void Fit_kidnap_lifter_rolls_on_sleeper_hits_knocks_out_and_carries_it()
    {
        var o = RunKidnapAttempt("none", kidnapHits: true);

        Assert.True(o.SawTempEnemy && o.SawPendingCrime && o.SawKidnapCrimeLog);
        Assert.True(o.VictimIncapacitated && o.VictimKidnapFlag, "hit on sleeper knocked it out and flagged it");
        Assert.True(o.XpAfter > o.XpBefore, "hit trained no assassination XP");
        Assert.Equal(o.Victim, o.LifterCarrying);
        Assert.Equal(o.Lifter, o.VictimCarriedBy);
        Assert.False(o.LifterKidnapping);
    }

    [Fact]
    public void Fit_kidnap_lifter_miss_wakes_sleeper_raises_alarm_and_trains()
    {
        var o = RunKidnapAttempt("none", kidnapHits: false);

        Assert.True(o.SawTempEnemy && o.SawPendingCrime && o.SawKidnapCrimeLog);
        Assert.True(o.SawAlarm, "miss raised no town alarm");
        Assert.True(o.SawIntruderMemory, "miss left no intruder memory");
        Assert.True(o.RecentlyWanted > 0, "miss left no recently-wanted mark");
        Assert.Equal(HeldState.None, o.VictimHeld);
        Assert.True(o.XpAfter > o.XpBefore, "miss trained no assassination XP");
        Assert.NotEqual(o.Victim, o.LifterCarrying);
        Assert.Equal(CharacterId.None, o.VictimCarriedBy);
        Assert.False(o.LifterKidnapping);
    }
}
