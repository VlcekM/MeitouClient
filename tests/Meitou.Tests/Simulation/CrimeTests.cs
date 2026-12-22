using System.Numerics;
using CoreMathSharp;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Simulation;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using Meitou.Tests.Combat;
using static Meitou.Tests.Bodies.BodyFixtures;
using static Meitou.Tests.Combat.CombatFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Crimes, witnesses and bounties (docs/simulation.md "Crimes and bounties", docs/game/economy.md section 11).
/// </summary>
public class CrimeTests
{
    // Factions: 0 the city (offers bounties; its police book crimes), 1 bandits (lawless), 2 the player (Nameless), 3 farmers (allied with the city
    // both ways, book nothing), 4 wildlife (not real), 5 rivals (hostile to the city both ways).
    const int City = 0, Bandits = 1, Player = 2, Farmers = 3, Wildlife = 4, Rivals = 5;

    static readonly Vector2 O = new(2000, 2000);

    static FactionRelations Relations()
    {
        FactionData F(string id, int def = 0, (string, int)[]? rel = null, bool offers = false, FundamentalType type = FundamentalType.Civilian,
                bool notReal = false) => new()
        {
            Id = id, Name = id, DefaultRelation = def, OffersBounties = offers, FundamentalType = type, NotReal = notReal,
            Relations = (rel ?? []).ToDictionary(r => r.Item1, r => r.Item2),
        };
        var table = FactionRelations.Build([
            F("city", 0, [("farmers", 60), ("rivals", -80)], offers: true),
            F("bandits", 0, type: FundamentalType.Bandit),
            F("Nameless", 10),
            F("farmers", 0, [("city", 60)]),
            F("wildlife", -100, notReal: true),
            F("rivals", 0, [("city", -80)]),
        ]);
        table.PlayerFaction = Player;
        return table;
    }

    // ------------------------------------------------------------------ the tables

    [Theory]
    [InlineData(CrimeCode.Murder, 5000)]
    [InlineData((CrimeCode)17, 500)]
    public void The_crime_table_pays_the_games_amount_and_an_unknown_code_the_default(CrimeCode code, int amount) => Assert.Equal(amount,
            CrimeTable.Amount(code));

    // ------------------------------------------------------------------ worlds

    sealed class Town : IDisposable
    {
        public SimWorld World { get; }
        public CombatSystem Combat { get; }
        public AggroSystem Aggro { get; }
        public CarrySystem Carry { get; }
        public CrimeSystem Crime { get; }
        public ArrestSystem Arrest { get; }
        public FactionRelations Relations { get; }

        public Town(ulong seed = 7, int threads = 1, int minPartition = 1)
        {
            Relations = CrimeTests.Relations();
            Combat = new CombatSystem(KatanaTechniques(), Constants, BaseGame, BodyOptions.Default, DuelFixture.Lengths,
                    new CombatOptions { SelfApproach = false, TickMedical = false, RecordLog = true })
            {
                Relations = Relations,
            };
            Aggro = new AggroSystem(Relations, new AggroSettings { RecordLog = true });
            Carry = new CarrySystem(BaseGame, BodyOptions.Default, 1) { Relations = Relations };
            Crime = new CrimeSystem(Relations, new CrimeSettings { RecordLog = true });
            Combat.Crimes = Crime;
            Carry.Crimes = Crime;
            Arrest = new ArrestSystem(Crime, BaseGame, new ArrestSettings { RecordLog = true }) { Carry = Carry };
            var walk = new OpenGroundWalkability((_, _) => 150);
            World = new SimWorld(new WorldSettings { Seed = seed, Threads = threads, PublishSnapshots = false, MinPartitionSize = minPartition },
                    walk,
                [new PlayerSystem(), new PursuitSystem(Combat), new MovementSystem(new PathService(walk, true)), new BodySystem(BaseGame), Carry,
                        Combat,
                 new RetaliationSystem(Combat), Aggro, Crime, Arrest]);
        }

        public void Dispose() => World.Dispose();

        /// <summary>
        /// An idle NPC alone in its squad, facing <paramref name="face"/> (null: along +Z).
        /// </summary>
        public CharacterId Npc(int faction, Vector2 at, Vector2? face = null, FundamentalType type = FundamentalType.Civilian, string name = "npc")
        {
            var cold = new Combatant { Name = name }.MakeCold();
            cold.Faction = faction;
            cold.NpcClass = type;
            cold.Inventory = new Inventory();
            var squad = new Squad { Id = World.Squads.NextId(), TemplateId = "t", Faction = faction, HomeCentre = at, HomeRadius = 20 };
            World.Squads.Add(squad);
            cold.SquadId = squad.Id;
            float yaw = face is { } f ? StrictMathF.Atan2(f.X - at.X, f.Y - at.Y) : 0;
            var id = World.Characters.Spawn(new CharacterHot { Position = new Vector3(at.X, 150, at.Y), Health = 100, MaxSpeed = 60, WalkSpeed = 15,
                    Yaw = yaw, Task = (byte)CharacterTask.Idle }, cold, 0);
            squad.Members.Add(id);
            squad.Leader = id;
            return id;
        }

        public CharacterId PlayerCharacter(Vector2 at, string name = "hero")
        {
            var cold = new Combatant { Name = name }.MakeCold();
            cold.Faction = Player;
            cold.IsPlayer = true;
            cold.NpcClass = FundamentalType.Adventurer;
            cold.Inventory = new Inventory();
            var squad = World.Squads.Find(1000) ?? AddSquad();
            cold.SquadId = squad.Id;
            var id = World.Characters.Spawn(new CharacterHot { Position = new Vector3(at.X, 150, at.Y), Health = 100, MaxSpeed = 60, WalkSpeed = 15 },
                    cold, 0);
            squad.Members.Add(id);
            if (squad.Leader.IsNone) squad.Leader = id;
            return id;

            Squad AddSquad()
            {
                var s = new Squad { Id = 1000, TemplateId = "p", Faction = Player };
                World.Squads.Add(s);
                return s;
            }
        }

        public CharacterCold Cold(CharacterId id) => World.Characters.Cold(id.Slot)!;
        public int Bounty(CharacterId id, int faction) => Cold(id).Bounties?.AmountFor(faction) ?? 0;
        public void Say(SimCommand c) => World.Commands.Enqueue(c);
        public IEnumerable<CrimeEvent> Events(CrimeEventKind kind) => Crime.Log.Where(e => e.Kind == kind);
    }

    /// <summary>
    /// Only Attack Unprovoked (row 61) books an Assault and marks the attacker ordered (<c>Task_FocusedMeleeAttack</c>'s flag, docs/game/combat.md);
    /// Attack Target (row 5) does neither. Catches every picked attack booking.
    /// </summary>
    [Fact]
    public void Attack_unprovoked_books_an_assault_and_marks_the_attacker_ordered_but_attack_target_does_not()
    {
        foreach (bool unprovoked in new[] { false, true })
        {
            using var t = new Town();
            var me = t.PlayerCharacter(O);
            var victim = t.Npc(City, O + new Vector2(0, 20), name: "victim");
            t.Say(new AttackOrder([me], victim) { Tick = t.World.Tick, Picked = true, Unprovoked = unprovoked });
            t.World.RunTicks(10);

            Assert.Equal(unprovoked, t.Cold(me).Pending?.Code == CrimeCode.Assault);
            Assert.Equal(unprovoked, t.Cold(me).Ordered);
        }
    }

    /// <summary>
    /// A conscious carried character is down for inventory transfers (docs/game/carry-loot.md "Theft and witnesses"). The right click and drag
    /// use their downed-owner codes and loot permission; a give still sets Theft, and putting the character down restores the standing codes.
    /// </summary>
    [Fact]
    public void Taking_from_a_conscious_carried_character_uses_the_downed_owner_rules()
    {
        using var t = new Town();
        var thief = t.PlayerCharacter(O);
        var victim = t.Npc(City, O, name: "carried civilian");
        var carrier = t.Npc(City, O, name: "carrier");
        var body = t.Cold(victim);
        body.CarriedBy = carrier;
        t.Cold(carrier).Carrying = victim;
        Assert.False(body.Medical!.Incapacitated);

        Assert.Equal(CrimeCode.Looting, CrimeSystem.TakeCode(t.World, t.Cold(thief), body, CrimeSystem.TakeKind.RightClick));
        Assert.Equal(CrimeCode.Theft, CrimeSystem.TakeCode(t.World, t.Cold(thief), body, CrimeSystem.TakeKind.Drag));

        body.NpcClass = FundamentalType.Bandit;   // loot is permitted while down, even while conscious on a shoulder
        Assert.Null(CrimeSystem.TakeCode(t.World, t.Cold(thief), body, CrimeSystem.TakeKind.RightClick));
        Assert.Null(CrimeSystem.TakeCode(t.World, t.Cold(thief), body, CrimeSystem.TakeKind.Drag));
        Assert.Equal(CrimeCode.Theft, CrimeSystem.TakeCode(t.World, t.Cold(thief), body, CrimeSystem.TakeKind.Give));

        body.CarriedBy = CharacterId.None;
        t.Cold(carrier).Carrying = CharacterId.None;
        Assert.Equal(CrimeCode.Theft, CrimeSystem.TakeCode(t.World, t.Cold(thief), body, CrimeSystem.TakeKind.RightClick));
        Assert.Equal(CrimeCode.Looting, CrimeSystem.TakeCode(t.World, t.Cold(thief), body, CrimeSystem.TakeKind.Drag));
    }

    // ------------------------------------------------------------------ witnesses

    [Fact]
    public void A_crime_seen_by_the_police_of_a_faction_that_offers_bounties_is_booked_and_one_they_did_not_see_is_forgotten()
    {
        using var t = new Town();
        var me = t.PlayerCharacter(O);
        var victim = t.Npc(City, O + new Vector2(0, 20), name: "victim");
        t.Npc(City, O + new Vector2(0, 250), face: O, type: FundamentalType.LawEnforcement, name: "officer");
        t.Say(new AttackOrder([me], victim) { Tick = t.World.Tick, Picked = true, Unprovoked = true });
        t.World.RunTicks(40);

        Assert.Equal(500, t.Bounty(me, City));

        var entry = t.Cold(me).Bounties!.Of(City)!;

        Assert.Equal(1 << (int)CrimeCode.Assault, entry.Crimes);
        Assert.Equal("city", entry.FactionName);
        Assert.Contains(t.World.TakeMessages(), m => m.Contains("wanted by city for Assault: bounty c.500"));

        // Booked once: more sweeps while the same crime is pending add nothing.
        t.World.RunTicks(60);

        Assert.Single(t.Events(CrimeEventKind.Booked));

        // Police looking the other way, out of sight: the loot of a knocked-out townsman is pending and then forgotten, with no bounty.
        using var u = new Town();
        var me2 = u.PlayerCharacter(O);
        var down2 = u.Npc(City, O + new Vector2(0, 20));
        u.Cold(down2).Inventory!.Add(new ItemInstance { Record = "bread", Name = "bread" });
        u.Cold(down2).Medical!.KnockOut(100000);
        u.Npc(City, O + new Vector2(0, 250), face: O + new Vector2(0, 600), type: FundamentalType.LawEnforcement);
        u.World.RunTicks(2);
        u.Say(new LootOrder([me2], down2) { Tick = u.World.Tick });
        u.World.RunTicks(30);

        Assert.Equal(CrimeCode.Looting, u.Cold(me2).Pending?.Code);

        u.World.RunTicks(150);

        Assert.Null(u.Cold(me2).Pending);
        Assert.Null(u.Cold(me2).Bounties);
        Assert.Empty(u.Events(CrimeEventKind.Witnessed));
    }

    /// <summary>
    /// The witness function (<c>FUN_140854d10</c>) ends in the booking call with no player test: a police witness books an NPC culprit's crime too.
    /// </summary>
    [Fact]
    public void A_crime_of_an_npc_culprit_seen_by_the_police_is_booked()
    {
        using var t = new Town();
        var thug = t.Npc(Rivals, O, name: "thug");
        var victim = t.Npc(City, O + new Vector2(0, 20), name: "victim");
        t.Npc(City, O + new Vector2(0, 250), face: O, type: FundamentalType.LawEnforcement, name: "officer");

        Assert.True(t.Crime.SetPending(t.World, thug.Slot, CrimeCode.Assault, City, t.World.Characters.IdOf(victim.Slot), CrimeSystem.MinTimer));

        t.World.RunTicks(40);

        Assert.Single(t.Events(CrimeEventKind.Booked));
    }

    [Fact]
    public void Picking_up_stolen_items_into_backpack_stacks_without_losing_stolen_mark()
    {
        using var t = new Town();
        t.World.TakeIntoBackpack = true;
        var hero = t.PlayerCharacter(O);
        var resident = t.Npc(City, O + new Vector2(40, 0), name: "shopkeeper");
        var house = new Meitou.Data.World.TownBuilding("shop", "b", "Shop", new(O.X, 150, O.Y), 0, false, false, [])
        {
            Zone = new Meitou.Data.World.ZoneCoordinate(20, 32),
        };
        var residentSquad = t.World.Squads.Find(t.Cold(resident).SquadId)!;
        residentSquad.HomeBuilding = house;
        t.World.Fixtures.NoteAssigned(house.Key, new SquadTemplate { Id = residentSquad.TemplateId, Name = "Shop" });

        var bag = new ItemInstance
        {
            Record = "bag", Name = "Wooden Backpack", Type = FcsRecordType.Container,
            AttachSlot = (int)Meitou.Data.Characters.AttachSlot.Backpack, Section = "backpack_attach",
            Contents = new Inventory(8, 5) { StackBonusMinimum = 1, StackBonusMult = 9 },
        };
        t.Cold(hero).Inventory!.Items.Add(bag);

        int id1 = t.World.GroundItems.Place(new ItemInstance { Record = "jug", Name = "Water Jug", Type = FcsRecordType.Item, StackLimit = 1 },
            new(O.X + 2, 150, O.Y), 0, $"{house.Key}/item0", City);
        int id2 = t.World.GroundItems.Place(new ItemInstance { Record = "jug", Name = "Water Jug", Type = FcsRecordType.Item, StackLimit = 1 },
            new(O.X + 3, 150, O.Y), 0, $"{house.Key}/item1", City);

        t.Say(new PickUpItemOrder([hero], id1) { Tick = t.World.Tick, Alt = true });
        t.World.RunTicks(10);
        t.Say(new PickUpItemOrder([hero], id2) { Tick = t.World.Tick, Alt = true });
        t.World.RunTicks(10);

        var stacked = Assert.Single(bag.Contents.Items);
        Assert.Equal("jug", stacked.Record);
        Assert.Equal(2, stacked.Quantity);
        Assert.Equal(City, stacked.StolenFrom);
        Assert.Equal(resident, stacked.Owner);
    }

    [Fact]
    public void Resident_mark_matches_between_occupied_and_unoccupied_buildings()
    {
        using var t = new Town();
        var occupied = new Meitou.Data.World.TownBuilding("bar", "b", "Bar", new(O.X, 150, O.Y), 0, false, true, [])
        {
            Zone = new Meitou.Data.World.ZoneCoordinate(20, 32),
            ResidentsTemplate = "t",
        };
        var empty = new Meitou.Data.World.TownBuilding("hideout", "b", "Hideout", new(O.X + 50, 150, O.Y), 0, false, false, [])
        {
            Zone = new Meitou.Data.World.ZoneCoordinate(20, 32),
            ResidentsTemplate = "empty_hideout",
        };

        var resident = t.Npc(City, O, name: "barman");
        var squad = t.World.Squads.Find(t.Cold(resident).SquadId)!;
        squad.HomeBuilding = occupied;

        Assert.Equal(City, CrimeSystem.ResidentMark(t.World, occupied.Key).Faction);
        Assert.Equal(resident, CrimeSystem.ResidentMark(t.World, occupied.Key).Owner);
        Assert.Equal(StolenMark.None, CrimeSystem.ResidentMark(t.World, empty.Key));
    }

    [Fact]
    public void Item_slots_keep_unoccupied_items_ownerless_wait_for_activating_residents_and_claim_human_transfers()
    {
        var itemRec = SyntheticTown.Rec("jug-3272", FcsRecordType.Item, "Water Jug");
        var groupRec = SyntheticTown.Rec("grp-3272", FcsRecordType.ItemPlacementGroup, "Shelf Group");
        groupRec.Ints["min respawn time"] = 1;
        groupRec.Ints["max respawn time"] = 1;
        groupRec.References["items"] = [SyntheticTown.Ref("jug-3272", 1, 100)];
        var factionRec = SyntheticTown.Rec("fac-3272", FcsRecordType.Faction, "Town Faction");
        var namelessRec = SyntheticTown.Rec("204-gamedata.base", FcsRecordType.Faction, "Nameless");
        var townRec = SyntheticTown.Rec("town-3272", FcsRecordType.Town, "Test Town");
        townRec.Ints["type"] = 2;
        townRec.Floats["size radius"] = 500;
        townRec.References["faction"] = [SyntheticTown.Ref("fac-3272")];

        var file = new FcsFile();
        file.Records.AddRange([itemRec, groupRec, factionRec, namelessRec, townRec]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");

        var pos = new Vector3(2000, 150, 2000);
        var zone = Meitou.Data.World.WorldLayout.ZoneOf(pos.X, pos.Z);
        var unoccupied = new Meitou.Data.World.TownBuilding("empty-b", "b", "Empty", pos, 0, false, false, [])
        {
            Zone = zone,
            ItemSlots = [new Meitou.Data.World.TownItemSlot($"{zone.X}.{zone.Y}:empty-b/item0", "grp-3272", pos + new Vector3(5, 0, 0), Quaternion.Identity, 0)],
        };
        var occupied = new Meitou.Data.World.TownBuilding("bar-b", "b", "Bar", pos + new Vector3(40, 0, 0), 0, false, true, [])
        {
            Zone = zone,
            ResidentsTemplate = "bar_res",
            ItemSlots = [new Meitou.Data.World.TownItemSlot($"{zone.X}.{zone.Y}:bar-b/item0", "grp-3272", pos + new Vector3(45, 0, 0), Quaternion.Identity, 0)],
        };
        var buildings = new Dictionary<string, List<Meitou.Data.World.TownBuilding>> { ["t0"] = [unoccupied, occupied] };
        var data = PopulationData.Create(db, [new Meitou.Data.World.TownPlacement("t0", "town-3272", pos, null)], buildings: buildings);
        int cityFaction = data.FactionIndex("fac-3272");
        int playerFaction = data.PlayerFaction;

        using var world = new SimWorld(new WorldSettings { Seed = 11, PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 150), []);
        world.Player.Faction = playerFaction;
        world.ActiveZones = new HashSet<Meitou.Data.World.ZoneCoordinate> { zone };

        // Simulate a loaded save with loose ownerless items in both buildings and an activating resident platoon for the bar.
        int emptyItem = world.GroundItems.Place(
            new ItemInstance { Record = "jug-3272", Name = "Water Jug", Type = FcsRecordType.Item, Saved = new FcsRecord() },
            unoccupied.ItemSlots[0].Position, 0, null, -1);
        int barItem = world.GroundItems.Place(
            new ItemInstance { Record = "jug-3272", Name = "Water Jug", Type = FcsRecordType.Item, Saved = new FcsRecord() },
            occupied.ItemSlots[0].Position, 0, null, -1);
        var pendingPlatoon = new Platoon
        {
            Id = 1, Key = 1UL, TemplateId = "bar_res", Faction = cityFaction, Origin = 0,
            State = PlatoonState.Activating, Stored = new StoredSquad { Name = "bar", HomeBuilding = occupied },
        };
        world.Platoons.Add(pendingPlatoon);

        world.ItemSlots.RegisterSite(world, data, 0);
        Assert.Equal(2, world.ItemSlots.Filled);
        // Step while resident platoon is still activating: OwnerPending must stay true, unoccupied stays ownerless.
        world.ItemSlots.Step(world, data);
        Assert.Equal(-1, world.GroundItems.Find(emptyItem)!.OwnedBy);
        Assert.Equal(-1, world.GroundItems.Find(barItem)!.OwnedBy);

        // Resident platoon finishes activating -> bar item claims resident faction on next Step; empty building stays ownerless.
        pendingPlatoon.State = PlatoonState.Loaded;
        var barSquad = new Meitou.Simulation.Factions.Squad { Id = 10, TemplateId = "bar_res", Faction = cityFaction, Town = 0, HomeBuilding = occupied };
        var barman = world.Characters.Spawn(new CharacterHot { Position = occupied.Position, Health = 100 },
            new CharacterCold { Name = "Barman", Faction = cityFaction, SquadId = barSquad.Id }, 0);
        barSquad.Leader = barman;
        barSquad.Members.Add(barman);
        world.Squads.Add(barSquad);
        world.RunTick();

        world.ItemSlots.Step(world, data);
        Assert.Equal(-1, world.GroundItems.Find(emptyItem)!.OwnedBy);
        Assert.Equal(cityFaction, world.GroundItems.Find(barItem)!.OwnedBy);

        // Transferring to a human faction (TakeOverBuilding / GiveHouse) claims loose items for that human faction.
        world.ItemSlots.TransferBuilding(world, occupied, playerFaction);
        Assert.Equal(playerFaction, world.GroundItems.Find(barItem)!.OwnedBy);
    }

    // ------------------------------------------------------------------ determinism

    /// <summary>
    /// A market: city police and townsfolk, farmers, a rival squad, and two player characters. At tick 30 the first assaults a townsman in view of
    /// the police (booked), the police go after it; at tick 300 the second loots a knocked-out farmer next to a policeman; hashes at six checkpoints,
    /// pinned in <see cref="GoldenHashTests"/>.
    /// </summary>
    internal static List<ulong> Scripted(int threads)
    {
        using var t = new Town(13, threads);
        var me = t.PlayerCharacter(O);
        var other = t.PlayerCharacter(O + new Vector2(2500, 0), "second");
        var townsman = t.Npc(City, O + new Vector2(0, 25));
        t.Npc(City, O + new Vector2(30, 200), face: O, type: FundamentalType.LawEnforcement);
        t.Npc(City, O + new Vector2(-30, 220), face: O, type: FundamentalType.LawEnforcement);
        t.Npc(City, O + new Vector2(-200, 0), face: O);
        var farmer = t.Npc(Farmers, O + new Vector2(2500, 20));
        t.Cold(farmer).Inventory!.Add(new ItemInstance { Record = "bread", Name = "bread", Quantity = 2 });
        t.Cold(farmer).Medical!.KnockOut(1000000);
        t.Npc(City, O + new Vector2(2520, 220), face: O + new Vector2(2500, 0), type: FundamentalType.LawEnforcement);
        t.Npc(Rivals, O + new Vector2(-1200, 1200), face: O + new Vector2(-1200, 0));
        var hashes = new List<ulong>();
        foreach (int target in new[] { 1, 30, 120, 300, 400, 900 })
        {
            t.World.RunTicks(target - (int)t.World.Tick);
            if (target == 30)
                t.Say(new AttackOrder([me], townsman) { Tick = t.World.Tick, Picked = true, Unprovoked = true });
            if (target == 300) t.Say(new LootOrder([other], farmer) { Tick = t.World.Tick });
            hashes.Add(t.World.StateHash());
        }
        var seen = (Booked: t.Events(CrimeEventKind.Booked).Count(), Witnessed: t.Events(CrimeEventKind.Witnessed).Count(),
            Fights: t.Aggro.Log.Count + t.Arrest.Log.Count(e => e.Kind is ArrestEventKind.Attack or ArrestEventKind.Arrest));

        // It covers what it is for: crimes booked (the assault and the loot), witnessed, and the police starting fights over a bounty.
        Assert.True(seen.Booked >= 2 && seen.Witnessed >= 2 && seen.Fights > 0, $"{seen}");
        Assert.NotEqual(hashes[^1], hashes[^2]);

        return hashes;
    }
}
