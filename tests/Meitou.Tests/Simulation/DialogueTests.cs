using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using static Meitou.Tests.Gameplay.EconomyTests;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Player conversations (docs/simulation.md "Dialogue", docs/game/dialogue.md) on an invented database.
/// </summary>
public class DialogueTests
{
    static FcsReference Ref(string id, int v0 = 0) => new(id, v0, 0, 0);

    /// <summary>
    /// A villager with two event-1 dialogues: "rich" (needs the player's money &gt;= 500, so it scores 1) greets with the GREETING word swap and
    /// offers to sell for c.100, which locks it; "plain" (score 0) says hello.
    /// </summary>
    static PopulationData Data() => PopulationData.Create(Db([
        Rec("204-gamedata.base", FcsRecordType.Faction, r => r.Name = "Nameless"),
        Rec("f-d", FcsRecordType.Faction, r => r.Name = "Villagers"),
        Rec("npc-d", FcsRecordType.Character, r => { r.Name = "Villager"; r.References["dialogue"] = [Ref("rich-d"), Ref("plain-d")]; }),
        Rec("money-d", FcsRecordType.DialogAction, r => r.Ints["condition name"] = DialogueConditions.PlayerMoney),
        Rec("pay-d", FcsRecordType.DialogAction, r => r.Ints["action name"] = DialogueActions.TakeMoney),
        Rec("rich-d", FcsRecordType.Dialogue, r => { r.References["conditions"] = [Ref("money-d", 500)]; r.References["lines"] = [Ref("rich-l")]; }),
        Rec("rich-l", FcsRecordType.DialogueLine,
                r => { r.Strings["text0"] = "/GREETING/, rich /YOURNAME/."; r.References["lines"] = [Ref("buy-l"), Ref("bye-l")]; }),
        Rec("buy-l", FcsRecordType.DialogueLine, r =>
        {
            r.Ints["speaker"] = (int)Talker.Target;
            r.Strings["text0"] = "Here, c./COST/.";
            r.References["effects"] = [Ref("pay-d", 100)];
            r.References["locks"] = [Ref("rich-d")];
        }),
        Rec("bye-l", FcsRecordType.DialogueLine, r => { r.Ints["speaker"] = (int)Talker.Target; r.Strings["text0"] = "Bye."; }),
        Rec("plain-d", FcsRecordType.Dialogue, r => r.References["lines"] = [Ref("plain-l")]),
        Rec("plain-l", FcsRecordType.DialogueLine, r => r.Strings["text0"] = "Hello."),
        Rec("greet-d", FcsRecordType.WordSwaps, r => { r.Name = "GREETING"; r.References["lines"] = [Ref("greet-l")]; }),
        Rec("greet-l", FcsRecordType.DialogueLine, r => r.Strings["text0"] = "well met"),
    ]), []);

    /// <summary>
    /// The Shinobi Thieves' gate (docs/game/factions-squads-towns.md "Faction rank") on the same ids: at rank 0 the villager says "I don't know you."
    /// and offers to join (c.10,000 and DA_INCREASE_FACTION_RANK capped at 1); at rank 1 (checked with `who` 1, which the game ignores) it offers to
    /// buy.
    /// </summary>
    static PopulationData Guild() => PopulationData.Create(Db([
        Rec("204-gamedata.base", FcsRecordType.Faction, r => r.Name = "Nameless"),
        Rec("f-d", FcsRecordType.Faction, r => r.Name = "Thieves"),
        Rec("npc-d", FcsRecordType.Character, r => { r.Name = "Villager"; r.References["dialogue"] = [Ref("stranger-d"), Ref("member-d")]; }),
        Rec("rank-d", FcsRecordType.DialogAction, r => r.Ints["condition name"] = 10),
        Rec("rank-who-d", FcsRecordType.DialogAction, r => { r.Ints["condition name"] = 10; r.Ints["who"] = 1; }),
        Rec("pay-d", FcsRecordType.DialogAction, r => r.Ints["action name"] = DialogueActions.TakeMoney),
        Rec("raise-d", FcsRecordType.DialogAction, r => r.Ints["action name"] = DialogueActions.IncreaseFactionRank),
        Rec("stranger-d", FcsRecordType.Dialogue,
                r => { r.References["conditions"] = [Ref("rank-d", 0)]; r.References["lines"] = [Ref("stranger-l")]; }),
        Rec("stranger-l", FcsRecordType.DialogueLine, r => { r.Strings["text0"] = "I don't know you."; r.References["lines"] = [Ref("join-l")]; }),
        Rec("join-l", FcsRecordType.DialogueLine, r =>
        {
            r.Ints["speaker"] = (int)Talker.Target;
            r.Strings["text0"] = "I'll join.";
            r.References["effects"] = [Ref("pay-d", 10000), Ref("raise-d", 1)];
        }),
        Rec("member-d", FcsRecordType.Dialogue,
                r => { r.References["conditions"] = [Ref("rank-who-d", 1)]; r.References["lines"] = [Ref("member-l")]; }),
        Rec("member-l", FcsRecordType.DialogueLine, r => r.Strings["text0"] = "Need to sell off some junk?"),
    ]), []);

    sealed class Village : IDisposable
    {
        public PopulationData Data { get; }
        public SimWorld World { get; }
        public DialogueSystem Dialogue { get; }
        public CharacterId Hero { get; }
        public CharacterId Villager { get; }

        public Village(int threads = 1, float apart = 20, PopulationData? data = null)
        {
            Data = data ?? DialogueTests.Data();
            Dialogue = new DialogueSystem(Data);
            var ground = new OpenGroundWalkability((_, _) => 150);
            World = new SimWorld(new WorldSettings { Seed = 5, Threads = threads, PublishSnapshots = false }, ground,
                    [new MovementSystem(new PathService(ground, true)), Dialogue]);
            World.Player.Faction = Data.PlayerFaction;
            Hero = Spawn("hero", Vector2.Zero, Data.PlayerFaction, true, "");
            Villager = Spawn("Villager", new Vector2(apart, 0), Data.FactionIndex("f-d"), false, "npc-d");
        }

        public void Dispose() => World.Dispose();

        CharacterId Spawn(string name, Vector2 at, int faction, bool player, string record)
        {
            var squad = new Squad { Id = World.Squads.NextId(), TemplateId = "t", Faction = faction, HomeCentre = at, HomeRadius = 10 };
            World.Squads.Add(squad);
            var cold = new Combat.Combatant { Name = name }.MakeCold();
            cold.Faction = faction;
            cold.IsPlayer = player;
            cold.RecordId = record;
            cold.Inventory = new Inventory();
            cold.SquadId = squad.Id;
            var id = World.Characters.Spawn(new CharacterHot { Position = new Vector3(at.X, 150, at.Y), Health = 100, MaxSpeed = 60, WalkSpeed = 15,
                    Task = (byte)CharacterTask.Idle }, cold, 0);
            squad.Members.Add(id);
            squad.Leader = id;
            return id;
        }

        public void Say(SimCommand c) => World.Commands.Enqueue(c with { Tick = World.Tick });
        public ConversationView? Talk => Dialogue.PublishConversation();

        /// <summary>
        /// The bubble <paramref name="who"/> shows now, or null.
        /// </summary>
        public string? Bubble(CharacterId who) => Dialogue.PublishSpeech().FirstOrDefault(b => b.Speaker == who)?.Text;
    }

    [Fact]
    public void The_best_scoring_passing_dialogue_is_said_with_its_word_swaps_and_its_effects_lock_it()
    {
        var data = Data();

        Assert.Equal(1, data.Dialogue.Node("rich-d")!.ListScore);   // one condition
        Assert.Equal(0, data.Dialogue.Node("plain-d")!.ListScore);

        using var v = new Village();
        v.World.Player.Money = 100;   // too poor for "rich": the condition fails, "plain" is said
        v.Say(new TalkOrder(v.Hero, v.Villager) { Tick = 0 });
        v.World.RunTicks(2);

        // a childless line ends the talk and is said as a bubble (FUN_1406839a0)
        Assert.Equal((null, "Hello."), (v.Talk, v.Bubble(v.Villager)));

        v.World.Player.Money = 1000;
        v.Say(new TalkOrder(v.Hero, v.Villager) { Tick = 0 });
        v.World.RunTicks(2);

        Assert.Equal("Well met, rich hero.", v.Talk!.Text);
        Assert.Equal(["Here, c.100. [c.100]", "Bye."], v.Talk.Choices);   // one " [c.N]" per take-money effect (FUN_140675320)

        v.Say(new DialogueChoice(0) { Tick = 0 });
        v.World.RunTicks(1);

        Assert.Null(v.Talk);   // nothing follows the reply
        Assert.Equal(900, v.World.Player.Money);

        var cold = v.World.Characters.Cold(v.Villager.Slot)!;

        Assert.True(cold.DialogueLocks!["rich-d"]);

        v.Say(new TalkOrder(v.Hero, v.Villager) { Tick = 0 });   // locked: back to "plain"
        v.World.RunTicks(2);

        Assert.Equal((null, "Hello."), (v.Talk, v.Bubble(v.Villager)));

        // The lock is saved as the original's lok0 pair.
        var state = new FcsRecord { StringId = "s", RecordType = FcsRecordType.GamestateCharacter };
        DialogueSave.Write(state, cold);

        Assert.Equal(("rich-d", true), (state.Strings["lok0"], state.Bools["lok0"]));

        var loaded = new Combat.Combatant { Name = "x" }.MakeCold();
        DialogueSave.Read(state, loaded);

        Assert.True(loaded.DialogueLocks!["rich-d"]);
    }

    /// <summary>
    /// DC 17 <c>IN_MY_BUILDING</c> follows the original's <c>isIndoors</c> handle (slot 59), which keeps the building on top of a roof or in a
    /// roofless part: Meitou's <see cref="SightMap.BuildingOf"/> is null there, but <see cref="SightMap.LocationBuildingOf"/> is the building.
    /// Covers the speaker's squad home with <c>who</c> 0 and a home-less speaker falling back to its own <c>isIndoors</c> with <c>who</c> 1.
    /// </summary>
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void IN_MY_BUILDING_counts_a_building_that_does_not_cover_the_speaker(bool home, int who)
    {
        using var v = new Village(data: HomeDialogue(who));
        var building = new TownBuilding("roofshop", "house", "Roofless Shop", Vector3.Zero, 0, false, false, []);
        v.World.Sight.Add(new RooflessRoom(building), building);
        var squad = v.World.Squads.Find(v.World.Characters.Cold(v.Villager.Slot)!.SquadId)!;
        squad.HomeBuilding = home ? building : null;
        v.World.RunTick();
        v.World.Sight.Update(v.World);
        v.World.Sight.Update(v.World);

        Assert.Equal(building.Key, v.World.Sight.LocationBuildingOf(v.Villager.Slot));
        Assert.Null(v.World.Sight.BuildingOf(v.Villager.Slot));
        Assert.True(v.Dialogue.CanTalk(v.World, v.Villager.Slot, v.Hero));
    }

    static PopulationData HomeDialogue(int who) => PopulationData.Create(Db([
        Rec("204-gamedata.base", FcsRecordType.Faction, r => r.Name = "Nameless"),
        Rec("f-d", FcsRecordType.Faction, r => r.Name = "Villagers"),
        Rec("npc-d", FcsRecordType.Character, r => { r.Name = "Villager"; r.References["dialogue"] = [Ref("home-d")]; }),
        Rec("home-c", FcsRecordType.DialogAction, r => { r.Ints["condition name"] = 17; r.Ints["who"] = who; }),
        Rec("home-d", FcsRecordType.Dialogue, r =>
        {
            r.References["conditions"] = [Ref("home-c", 1)];
            r.References["lines"] = [Ref("home-l")];
        }),
        Rec("home-l", FcsRecordType.DialogueLine, r => r.Strings["text0"] = "Welcome."),
    ]), []);

    sealed class RooflessRoom(TownBuilding building) : ISightSource
    {
        public InteriorVolume? Room(TownBuilding b) => b.Key == building.Key
            ? new(b.Key, [new(-100, -100), new(100, -100), new(100, 100), new(-100, 100)], -50, 200)
            : null;
        public IReadOnlyList<WorldLight> Lights(TownBuilding b) => [];
    }

    /// <summary>
    /// DC 46 refuses a carried body the buyer regards as friendly (slot 126, docs/game/dialogue.md "Conditions"), even when its NPC class is
    /// eligible. A neutral or enemy body is offered; a temporary ally tag changes that without changing either faction or the customer's
    /// relationship.
    /// </summary>
    [Fact]
    public void A_slave_sale_offer_rejects_a_body_the_buyer_regards_as_friendly()
    {
        var data = PopulationData.Create(Db([
            Rec("204-gamedata.base", FcsRecordType.Faction, r => r.Name = "Nameless"),
            Rec("f-d", FcsRecordType.Faction, r => r.Name = "Slavers"),
            Rec("npc-d", FcsRecordType.Character, r => r.References["dialogue"] = [Ref("offer-d")]),
            Rec("carried-d", FcsRecordType.DialogAction, r => { r.Ints["condition name"] = 46; r.Ints["who"] = 1; }),
            Rec("offer-d", FcsRecordType.Dialogue, r =>
            {
                r.References["conditions"] = [Ref("carried-d", 1)];
                r.References["lines"] = [Ref("offer-l")];
            }),
            Rec("offer-l", FcsRecordType.DialogueLine, r => r.Strings["text0"] = "A new slave?"),
        ]), []);
        using var v = new Village(data: data);
        var body = new Combat.Combatant { Name = "captive" }.MakeCold();
        body.Faction = data.PlayerFaction;
        body.NpcClass = Meitou.Data.Gameplay.FundamentalType.Adventurer;
        var id = v.World.Characters.Spawn(new CharacterHot { Position = new Vector3(0, 150, 0), Health = 100 }, body, 0);
        v.World.Characters.Cold(v.Hero.Slot)!.Carrying = id;
        body.CarriedBy = v.Hero;

        Assert.True(v.Dialogue.CanTalk(v.World, v.Villager.Slot, v.Hero));

        int buyerSquad = v.World.Characters.Cold(v.Villager.Slot)!.SquadId;
        v.Dialogue.Memory.Flag(v.World, buyerSquad, id, MemoryTag.TempEnemy);
        Assert.True(v.Dialogue.CanTalk(v.World, v.Villager.Slot, v.Hero));

        v.Dialogue.Memory.ClearShort(buyerSquad, id, MemoryTag.TempEnemy);
        v.Dialogue.Memory.Flag(v.World, buyerSquad, id, MemoryTag.TempAlly);
        Assert.False(v.Dialogue.CanTalk(v.World, v.Villager.Slot, v.Hero));
    }

    /// <summary>
    /// A dumb villager (Agnu, Ray) with one dialogue; <paramref name="listed"/>: the dialogue's <c>is character</c> names it.
    /// </summary>
    static PopulationData Dumb(bool listed) => PopulationData.Create(Db([
        Rec("204-gamedata.base", FcsRecordType.Faction, r => r.Name = "Nameless"),
        Rec("f-d", FcsRecordType.Faction, r => r.Name = "Villagers"),
        Rec("npc-d", FcsRecordType.Character, r => { r.Name = "Villager"; r.Bools["dumb"] = true; r.References["dialogue"] = [Ref("plain-d")]; }),
        Rec("plain-d", FcsRecordType.Dialogue,
                r => { r.References["lines"] = [Ref("plain-l")]; if (listed) r.References["is character"] = [Ref("npc-d")]; }),
        Rec("plain-l", FcsRecordType.DialogueLine, r => r.Strings["text0"] = "Hello."),
    ]), []);

    [Fact]
    public void A_dumb_character_answers_talk_whatever_its_is_character_list()
    {
        // The line check (FUN_140678f30) has no dumb rule: only the interjector and arrival banter finders have it, so Agnu answers (#446).
        using (var v = new Village(data: Dumb(listed: false)))
        {
            v.Say(new TalkOrder(v.Hero, v.Villager) { Tick = 0 });
            v.World.RunTicks(2);

            Assert.Equal("Hello.", v.Bubble(v.Villager));
        }
        using (var v = new Village(data: Dumb(listed: true)))
        {
            v.Say(new TalkOrder(v.Hero, v.Villager) { Tick = 0 });
            v.World.RunTicks(2);

            Assert.Equal("Hello.", v.Bubble(v.Villager));
        }
    }

    [Fact]
    public void Joining_the_guild_raises_its_rank_to_the_cap_and_switches_its_dialogue()
    {
        using var v = new Village(data: Guild());
        int guild = v.Data.FactionIndex("f-d");
        v.World.Player.Money = 12000;
        v.Say(new TalkOrder(v.Hero, v.Villager) { Tick = 0 });
        v.World.RunTicks(2);

        Assert.Equal(("I don't know you.", "I'll join. [c.10,000]"), (v.Talk!.Text, v.Talk.Choices.Single()));

        v.Say(new DialogueChoice(0) { Tick = 0 });
        v.World.RunTicks(1);

        Assert.Equal((1, 2000), (v.Data.Relations.Rank(guild), v.World.Player.Money));

        v.Say(new TalkOrder(v.Hero, v.Villager) { Tick = 0 });
        v.World.RunTicks(2);

        Assert.Equal("Need to sell off some junk?", v.Bubble(v.Villager));
        Assert.False(v.Data.Relations.RaiseRank(guild, 1));   // the join line's cap
        Assert.Equal(1, v.Data.Relations.Rank(guild));
    }

    /// <summary>
    /// A guard greets a stranger of another squad and faction he sees on his sight pass (event 3; its line refuses player targets), the chain
    /// passes to the line the stranger says back (speaker T_TARGET), and the guard's third line has a crowd trigger: the whole squad, the guard
    /// with it, cheers (event 74), the cheer taking the place of the line that set it off and turning the mate to the stranger, whom it greets too.
    /// </summary>
    [Fact]
    public void A_greeting_between_npcs_sets_off_the_crowd_and_the_target_answers()
    {
        var data = PopulationData.Create(Db([
            Rec("204-gamedata.base", FcsRecordType.Faction, r => r.Name = "Nameless"),
            Rec("f-d", FcsRecordType.Faction, r => r.Name = "Villagers"),
            Rec("f-o", FcsRecordType.Faction, r => r.Name = "Drifters"),
            Rec("guard-c", FcsRecordType.Character, r => { r.Name = "Guard"; r.References["dialogue package"] = [Ref("guard-p")]; }),
            Rec("guard-p", FcsRecordType.DialoguePackage, r => r.References["dialogs"] = [Ref("hail-d", 3)]),
            Rec("player-dc", FcsRecordType.DialogAction, r => { r.Ints["condition name"] = 36; r.Ints["who"] = (int)Talker.Target; }),
            Rec("hail-d", FcsRecordType.Dialogue, r => { r.Bools["monologue"] = true; r.References["lines"] = [Ref("hail-l")]; }),
            Rec("hail-l", FcsRecordType.DialogueLine, r =>
            {
                r.Strings["text0"] = "Hail, /YOURNAME/.";
                r.References["conditions"] = [Ref("player-dc", 0)];
                r.References["lines"] = [Ref("answer-l")];
            }),
            Rec("answer-l", FcsRecordType.DialogueLine, r =>
            {
                (r.Ints["speaker"], r.Strings["text0"]) = ((int)Talker.Target, "Hail yourself.");
                r.References["lines"] = [Ref("cheer-on-l")];
            }),
            Rec("cheer-on-l", FcsRecordType.DialogueLine, r =>
            {
                r.Strings["text0"] = "Cheer, lads!";
                r.References["crowd trigger"] = [Ref("cheer-d", 100)];
            }),
            Rec("cheer-d", FcsRecordType.Dialogue, r => { r.Bools["monologue"] = true; r.References["lines"] = [Ref("cheer-l")]; }),
            Rec("cheer-l", FcsRecordType.DialogueLine, r => r.Strings["text0"] = "Hurrah!"),
        ]), []);
        var dialogue = new DialogueSystem(data, new DialogueSettings { AmbientEvents = true });
        var ground = new OpenGroundWalkability((_, _) => 150);
        var senses = new Meitou.Simulation.Aggro.AggroSystem(data.Relations);
        var bodies = new Meitou.Simulation.Bodies.BodySystem(Meitou.Tests.Bodies.BodyFixtures.BaseGame);
        var sight = new Meitou.Simulation.Perception.SightSystem(data);
        using var world = new SimWorld(new WorldSettings { Seed = 5, PublishSnapshots = false }, ground, [bodies, senses, dialogue, sight]);
        world.Player.Faction = data.PlayerFaction;
        world.ViewPosition = new Vector3(0, 150, 100);   // NPCs look at NPCs only in view (+0x1a9); all face +Z
        int villagers = data.FactionIndex("f-d");
        Squad? last = null;
        CharacterId Spawn(string name, float z, int faction, bool player, string record, bool join = false)
        {
            if (!join)
            {
                last = new Squad { Id = world.Squads.NextId(), TemplateId = "t", Faction = faction };
                world.Squads.Add(last);
            }
            var cold = new Combat.Combatant { Name = name }.MakeCold();
            (cold.Faction, cold.IsPlayer, cold.RecordId, cold.Inventory, cold.SquadId) = (faction, player, record, new Inventory(), last!.Id);
            var id = world.Characters.Spawn(new CharacterHot { Position = new Vector3(0, 150, z), Health = 100, MaxSpeed = 60, WalkSpeed = 15,
                    Task = (byte)CharacterTask.Idle }, cold, 0);
            last.Members.Add(id);
            if (!join) last.Leader = id;
            return id;
        }
        Spawn("hero", 0, data.PlayerFaction, true, "");
        Spawn("Guard", 100, villagers, false, "guard-c");
        Spawn("Mate", 200, villagers, false, "guard-c", join: true);   // past the stranger: only the guard faces him at first
        Spawn("Stranger", 150, data.FactionIndex("f-o"), false, "");   // of a faction the guards do not regard as friendly

        var said = new HashSet<string>();
        for (int i = 0; i < 400; i++)
        {
            world.RunTicks(1);
            foreach (var s in dialogue.PublishSpeech()) said.Add($"{world.Characters.Cold(s.Speaker.Slot)!.Name}: {s.Text}");
        }

        string[] all = [.. said.Order()];

        // The mate's cheer turns it once to face the target, the stranger behind it (FUN_140683f90, docs/game/dialogue.md "Ambient
        // conversations"), whom it then sees and greets too.
        Assert.Equal(["Guard: Hail, Stranger.", "Guard: Hurrah!", "Mate: Hail, Stranger.", "Mate: Hurrah!", "Stranger: Hail yourself."], all);
    }

    /// <summary>
    /// A guard's line with DA_TALK_TO_LEADER sends his squad's leader, 200 away, to the hero; within reach the leader opens the conversation window
    /// (event 1).
    /// </summary>
    [Fact]
    public void Talk_to_leader_sends_the_leader_to_open_a_conversation()
    {
        var data = PopulationData.Create(Db([
            Rec("204-gamedata.base", FcsRecordType.Faction, r => r.Name = "Nameless"),
            Rec("f-d", FcsRecordType.Faction, r => r.Name = "Villagers"),
            Rec("guard-c", FcsRecordType.Character, r => { r.Name = "Guard"; r.References["dialogue"] = [Ref("ask-d")]; }),
            Rec("boss-c", FcsRecordType.Character, r => { r.Name = "Boss"; r.References["dialogue"] = [Ref("boss-d")]; }),
            Rec("leader-da", FcsRecordType.DialogAction, r => r.Ints["action name"] = DialogueActions.TalkToLeader),
            Rec("ask-d", FcsRecordType.Dialogue, r => r.References["lines"] = [Ref("ask-l")]),
            Rec("ask-l", FcsRecordType.DialogueLine,
                    r => { r.Strings["text0"] = "Talk to the boss."; r.References["effects"] = [Ref("leader-da")]; }),
            Rec("boss-d", FcsRecordType.Dialogue, r => r.References["lines"] = [Ref("boss-l")]),
            Rec("boss-l", FcsRecordType.DialogueLine, r => { r.Strings["text0"] = "What do you want?"; r.References["lines"] = [Ref("nothing-l")]; }),
            Rec("nothing-l", FcsRecordType.DialogueLine, r => { r.Ints["speaker"] = (int)Talker.Target; r.Strings["text0"] = "Nothing."; }),
        ]), []);
        var dialogue = new DialogueSystem(data);
        var ground = new OpenGroundWalkability((_, _) => 150);
        using var world = new SimWorld(new WorldSettings { Seed = 5, PublishSnapshots = false }, ground,
                [new MovementSystem(new PathService(ground, true)), dialogue]);
        world.Player.Faction = data.PlayerFaction;
        int villagers = data.FactionIndex("f-d");
        Squad? last = null;
        CharacterId Spawn(string name, float x, int faction, bool player, string record, bool join = false)
        {
            if (!join)
            {
                last = new Squad { Id = world.Squads.NextId(), TemplateId = "t", Faction = faction };
                world.Squads.Add(last);
            }
            var cold = new Combat.Combatant { Name = name }.MakeCold();
            (cold.Faction, cold.IsPlayer, cold.RecordId, cold.Inventory, cold.SquadId) = (faction, player, record, new Inventory(), last!.Id);
            var id = world.Characters.Spawn(new CharacterHot { Position = new Vector3(x, 150, 0), Health = 100, MaxSpeed = 60, WalkSpeed = 15,
                    Task = (byte)CharacterTask.Idle }, cold, 0);
            last.Members.Add(id);
            if (!join) last.Leader = id;
            return id;
        }
        var hero = Spawn("hero", 0, data.PlayerFaction, true, "");
        var boss = Spawn("Boss", 220, villagers, false, "boss-c");
        var guard = Spawn("Guard", 20, villagers, false, "guard-c", join: true);

        world.Commands.Enqueue(new TalkOrder(hero, guard) { Tick = world.Tick });
        world.RunTicks(2);

        // the guard's childless line ends the talk as a bubble (FUN_1406839a0); its effect still sends the leader
        Assert.Null(dialogue.PublishConversation());
        Assert.Equal("Talk to the boss.", dialogue.PublishSpeech().Single(b => b.Speaker == guard).Text);

        for (int i = 0; i < 600 && dialogue.PublishConversation() is null; i++) world.RunTicks(1);
        var talk = dialogue.PublishConversation();

        Assert.NotNull(talk);
        Assert.Equal((boss, "What do you want?"), (talk.Npc, talk.Text));
    }

    /// <summary>
    /// A slaver of the jail town's faction whose reply carries DA 42 (CHOOSE_SLAVES_BUYING) lists its caged slave at the formula price, trunc(20 + 15
    /// + 10.4) x 100 (docs/game/economy.md 12); buying it takes the money and frees it from cage and slavery, without joining the hero's squad.
    /// </summary>
    [Fact]
    public void Buying_a_caged_slave_lists_it_at_its_value_and_paying_frees_it()
    {
        var data = ArrestTests.Town([
            Rec("slaver-c", FcsRecordType.Character, r => { r.Name = "Slaver"; r.References["dialogue"] = [Ref("trade-d")]; }),
            Rec("buy-da", FcsRecordType.DialogAction, r => r.Ints["action name"] = 42),
            Rec("trade-d", FcsRecordType.Dialogue, r => r.References["lines"] = [Ref("trade-l")]),
            Rec("trade-l", FcsRecordType.DialogueLine, r => { r.Strings["text0"] = "Looking to trade?"; r.References["lines"] = [Ref("buy-l")]; }),
            Rec("buy-l", FcsRecordType.DialogueLine,
                    r =>
                    {
                        r.Ints["speaker"] = (int)Talker.Target;
                        r.Strings["text0"] = "I'm looking to buy some slaves";
                        r.References["effects"] = [Ref("buy-da")];
                    }),
        ]);
        var dialogue = new DialogueSystem(data);
        var ground = new OpenGroundWalkability((_, _) => 150);
        using var world = new SimWorld(new WorldSettings { Seed = 5, PublishSnapshots = false }, ground,
                [new MovementSystem(new PathService(ground, true)), dialogue]);
        world.Fixtures.RegisterSite(world, data, 0);
        world.Player.Faction = data.PlayerFaction;
        int city = data.FactionIndex("50-a");
        var centre = new Vector3(2000, 150, 2000);
        CharacterId Spawn(string name, Vector3 at, Squad squad, Action<CharacterCold> tweak)
        {
            var cold = new Combat.Combatant { Name = name }.MakeCold();
            (cold.Inventory, cold.SquadId) = (new Inventory(), squad.Id);
            tweak(cold);
            var id = world.Characters.Spawn(new CharacterHot { Position = at, Health = 100, MaxSpeed = 60, WalkSpeed = 15,
                    Task = (byte)CharacterTask.Idle }, cold, 0);
            squad.Members.Add(id);
            if (squad.Leader.IsNone) squad.Leader = id;
            return id;
        }
        Squad NewSquad(int faction, int town = -1)
        {
            var s = new Squad { Id = world.Squads.NextId(), TemplateId = "t", Faction = faction, Town = town,
                    HomeCentre = new Vector2(centre.X, centre.Z), HomeRadius = 500 };
            world.Squads.Add(s);
            return s;
        }
        var players = NewSquad(data.PlayerFaction);
        var slavers = NewSquad(city, town: 0);
        var hero = Spawn("hero", centre + new Vector3(100, 0, 20), players, c => (c.Faction, c.IsPlayer) = (data.PlayerFaction, true));
        var slaver = Spawn("Slaver", centre + new Vector3(100, 0, 0), slavers, c => (c.Faction, c.RecordId) = (city, "slaver-c"));
        var slave = Spawn("Slave", centre, NewSquad(city), c =>
        {
            c.Faction = city;
            (c.Stats![StatsEnumerated.Strength], c.Stats[StatsEnumerated.MeleeAttack], c.Stats[StatsEnumerated.Dexterity]) = (20, 15, 10.4f);
        });
        var sc = world.Characters.Cold(slave.Slot)!;
        Meitou.Simulation.Locks.FixtureRegistry.Enslave(world, sc, city);
        var cage = world.Fixtures.Find("0.0:cageA")!;

        Assert.True(world.Fixtures.Imprison(world, slave, cage));

        world.Player.Money = 10000;

        world.Commands.Enqueue(new TalkOrder(hero, slaver) { Tick = world.Tick });
        world.RunTicks(2);

        Assert.Equal("Looking to trade?", dialogue.PublishConversation()!.Text);

        world.Commands.Enqueue(new DialogueChoice(0) { Tick = world.Tick });
        world.RunTicks(2);
        var window = dialogue.PublishCharacterTrade()!;

        Assert.Equal("Buying Slaves", window.Title);
        Assert.Equal([(slave, 4500L)], window.Rows.Select(r => (r.Character, r.Price)));

        world.Commands.Enqueue(new ConfirmCharacterTrade([slave]) { Tick = world.Tick });
        world.RunTicks(2);

        Assert.Null(dialogue.PublishCharacterTrade());
        Assert.Equal(5500, world.Player.Money);
        Assert.Equal((0, false, false), (sc.SlaveState, sc.IsImprisoned, sc.IsPlayer));
        Assert.False(cage.Lock!.Locked);
        Assert.DoesNotContain(slave, players.Members);
    }

    /// <summary>
    /// An organic talker with a Skeleton squad mate is offered only <c>[Leave]</c> on a robot-only opening line when
    /// <see cref="SimWorld.RobotReplyFix"/> is on, and the robot reply when it is off or the talker is a robot or wears a replaced limb (#1468).
    /// </summary>
    [Fact]
    public void Organic_talker_with_a_skeleton_mate_hides_robot_replies_when_RobotReplyFix_is_on()
    {
        var db = Db([
            Rec("204-gamedata.base", FcsRecordType.Faction, r => r.Name = "Nameless"),
            Rec("f-d", FcsRecordType.Faction, r => r.Name = "Doctors"),
            Rec("human-r", FcsRecordType.Race, r => r.Name = "Greenlander"),
            Rec("skel-r", FcsRecordType.Race, r =>
            {
                r.Name = "Skeleton";
                r.Bools["is robot"] = true;
            }),
            Rec("doc-c", FcsRecordType.Character, r =>
            {
                r.Name = "Skeleton Doctor";
                r.References["dialogue"] = [Ref("skeldoc-d")];
            }),
            Rec("skeldoc-d", FcsRecordType.Dialogue, r => r.References["lines"] = [Ref("open-l")]),
            Rec("open-l", FcsRecordType.DialogueLine, r =>
            {
                r.Strings["text0"] = "Need repairs?";
                r.References["target race"] = [Ref("skel-r")];
                r.References["lines"] = [Ref("reply-l")];
            }),
            Rec("reply-l", FcsRecordType.DialogueLine, r =>
            {
                r.Ints["speaker"] = (int)Talker.Target;
                r.Strings["text0"] = "Yeah, my parts are wearing out.";
            }),
        ]);
        var data = PopulationData.Create(db, []);
        var humanRace = new RaceData { StringId = "human-r", Name = "Greenlander", IsRobot = false };
        var skelRace = new RaceData { StringId = "skel-r", Name = "Skeleton", IsRobot = true };
        var dialogue = new DialogueSystem(data);
        var ground = new OpenGroundWalkability((_, _) => 150);
        using var world = new SimWorld(new WorldSettings { Seed = 5, PublishSnapshots = false }, ground,
            [new MovementSystem(new PathService(ground, true)), dialogue]);
        world.Player.Faction = data.PlayerFaction;

        Squad NewSquad(int faction)
        {
            var s = new Squad { Id = world.Squads.NextId(), TemplateId = "t", Faction = faction, HomeCentre = Vector2.Zero, HomeRadius = 50 };
            world.Squads.Add(s);
            return s;
        }
        CharacterId Spawn(string name, Vector2 at, Squad squad, int faction, bool player, string record, RaceData race)
        {
            var cold = new Combat.Combatant { Name = name }.MakeCold();
            cold.Faction = faction;
            cold.IsPlayer = player;
            cold.RecordId = record;
            cold.Race = race;
            cold.Inventory = new Inventory();
            cold.SquadId = squad.Id;
            var id = world.Characters.Spawn(new CharacterHot { Position = new Vector3(at.X, 150, at.Y), Health = 100, MaxSpeed = 60, WalkSpeed = 15,
                Task = (byte)CharacterTask.Idle }, cold, 0);
            squad.Members.Add(id);
            if (squad.Leader.IsNone) squad.Leader = id;
            return id;
        }

        var players = NewSquad(data.PlayerFaction);
        var npcs = NewSquad(data.FactionIndex("f-d"));
        var organic = Spawn("Organic", Vector2.Zero, players, data.PlayerFaction, true, "", humanRace);
        var skeleton = Spawn("Skeleton", new Vector2(10, 0), players, data.PlayerFaction, true, "", skelRace);
        var doc = Spawn("Doctor", new Vector2(20, 0), npcs, data.FactionIndex("f-d"), false, "doc-c", skelRace);

        // Fix on: organic talker without robot limbs sees only [Leave].
        world.Commands.Enqueue(new TalkOrder(organic, doc) { Tick = world.Tick });
        world.RunTicks(2);
        Assert.Equal("Need repairs?", dialogue.PublishConversation()!.Text);
        Assert.Equal(["[Leave]"], dialogue.PublishConversation()!.Choices);
        world.Commands.Enqueue(new DialogueChoice(0) { Tick = world.Tick });
        world.RunTicks(1);
        Assert.Null(dialogue.PublishConversation());

        // Fix off: original behaviour offers the robot reply to the organic talker.
        world.RobotReplyFix = false;
        world.Commands.Enqueue(new TalkOrder(organic, doc) { Tick = world.Tick });
        world.RunTicks(2);
        Assert.Equal(["Yeah, my parts are wearing out."], dialogue.PublishConversation()!.Choices);
        world.Commands.Enqueue(new DialogueChoice(0) { Tick = world.Tick });
        world.RunTicks(1);

        // Fix on with a replaced limb or a robot talker: the robot reply is offered.
        world.RobotReplyFix = true;
        var oc = world.Characters.Cold(organic.Slot)!;
        var arm = new BodyPartTemplate { StringId = "arm", Name = "Left arm", Type = BodyPartType.Arm };
        var limb = new Meitou.Simulation.Bodies.HealthPart(arm, 1, 100)
        {
            Limb = Meitou.Simulation.Bodies.LimbState.Replaced,
        };
        oc.Medical = new Meitou.Simulation.Bodies.MedicalState([limb]);
        world.Commands.Enqueue(new TalkOrder(organic, doc) { Tick = world.Tick });
        world.RunTicks(2);
        Assert.Equal(["Yeah, my parts are wearing out."], dialogue.PublishConversation()!.Choices);
        world.Commands.Enqueue(new DialogueChoice(0) { Tick = world.Tick });
        world.RunTicks(1);

        world.Commands.Enqueue(new TalkOrder(skeleton, doc) { Tick = world.Tick });
        world.RunTicks(2);
        Assert.Equal(["Yeah, my parts are wearing out."], dialogue.PublishConversation()!.Choices);
    }

    /// <summary>
    /// The hero walks 300 up to the villager and talks twice (rich, buying; then plain), pinned in <see cref="GoldenHashTests"/>.
    /// </summary>
    internal static List<ulong> Scripted(int threads)
    {
        using var v = new Village(threads, apart: 300);
        v.World.Player.Money = 1000;
        var hashes = new List<ulong>();
        string said = "";
        foreach (int target in new[] { 1, 60, 300, 310, 320, 400 })
        {
            v.World.RunTicks(target - (int)v.World.Tick);
            if (target == 1) v.Say(new TalkOrder(v.Hero, v.Villager) { Tick = 0 });
            if (target == 300) said += v.Talk?.Text + "|";
            if (target == 320) said += v.Bubble(v.Villager) + "|";   // "Hello." is childless: said as a bubble (FUN_1406839a0)
            if (target == 300) v.Say(new DialogueChoice(0) { Tick = 0 });
            if (target == 310) v.Say(new TalkOrder(v.Hero, v.Villager) { Tick = 0 });
            hashes.Add(v.World.StateHash());
        }

        Assert.Equal("Well met, rich hero.|Hello.|", said);   // it covers what it is for: an approach, a choice with effects, the lock

        return hashes;
    }
}
