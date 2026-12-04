using System.Numerics;
using CoreMathSharp;
using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Tests.Combat;
using static Meitou.Tests.Bodies.BodyFixtures;
using static Meitou.Tests.Combat.CombatFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Faction relations driving fights: the relation table's rules, the auto-aggro, the chase give-up, the player's self-defence and deeds.
/// </summary>
public class AggroTests
{
    // Factions: 0 raiders, 1 villagers (raiders hate them), 2 nomads (raiders hate them but coexist), 3 friends (allied to the raiders), 4 hermits
    // (the raiders' own list says hostile, only the hermits list the raiders as coexisting: attacked), 5 the player (Nameless, no table of its own),
    // 6 wildlife (not real), 7 townsfolk (neutral to everyone, the player's victims).
    const int Raiders = 0, Villagers = 1, Nomads = 2, Friends = 3, Hermits = 4, Player = 5, Wildlife = 6, Townsfolk = 7;

    // The shop scenarios (docs/game/ai-tasks.md "Combat goals"): 0 the town (the shop's; it hates the bandits), 1 bandits (they hate nobody, so they
    // start no fight), 2 drifters.
    const int Town = 0, Bandits = 1, Drifters = 2;

    #region Test world

    static FactionRelations Relations()
    {
        FactionData F(string id, int def = 0, (string, int)[]? rel = null, string[]? coexist = null, bool notReal = false) => new()
        {
            Id = id, Name = id, DefaultRelation = def, NotReal = notReal,
            Relations = (rel ?? []).ToDictionary(r => r.Item1, r => r.Item2),
            Coexistence = coexist ?? [],
        };
        var table = FactionRelations.Build([
            F("raiders", 0, [("villagers", -80), ("nomads", -80), ("friends", 70), ("hermits", -80), ("Nameless", -60)], ["nomads"]),
            F("villagers"),
            F("nomads"),
            F("friends", 0, [("raiders", 70)]),
            F("hermits", 0, null, ["raiders"]),
            F("Nameless", 10, [("raiders", 40)]),
            F("wildlife", -100, notReal: true),
            F("townsfolk", 10),
        ]);
        table.PlayerFaction = Player;
        return table;
    }

    // ------------------------------------------------------------------ worlds

    sealed class Arena(SimWorld world, CombatSystem combat, AggroSystem aggro, FactionRelations relations) : IDisposable
    {
        public SimWorld World { get; } = world;
        public CombatSystem Combat { get; } = combat;
        public AggroSystem Aggro { get; } = aggro;
        public FactionRelations Relations { get; } = relations;
        public void Dispose() => World.Dispose();

        public Squad Squad(int faction, Vector2 home, params Vector2[] at) => FacingSquad(faction, home, null, at);

        /// <summary>
        /// A squad whose members face <paramref name="face"/> (null: yaw 0, along +Z); the original's NPCs see only ahead (the view cone) and hear
        /// only movers.
        /// </summary>
        public Squad FacingSquad(int faction, Vector2 home, Vector2? face, params Vector2[] at) =>
            SquadOf(faction, home, false, [.. at.Select(p => (p, face is { } f ? StrictMathF.Atan2(f.X - p.X, f.Y - p.Y) : 0f))]);

        /// <summary>
        /// A squad with each member's position and yaw; <paramref name="idle"/> makes them stand (no wandering, so they make no noise).
        /// </summary>
        public Squad SquadOf(int faction, Vector2 home, bool idle, params (Vector2 At, float Yaw)[] members) => SquadOf(faction, home, idle, -1,
                members);

        /// <summary>
        /// The active half of a roaming platoon of <paramref name="template"/> (the population's stand-in), whose blackboard the AI makes of the
        /// template's AI packages as for every squad; its members standing and facing along +Z.
        /// </summary>
        public Squad Roamers(int faction, string template, Vector2 home, params Vector2[] at)
        {
            var platoon = new Platoon { Id = World.Platoons.NextId(), Origin = 0, TemplateId = template, Key = 1, Faction = faction,
                    State = PlatoonState.Loaded };
            World.Platoons.Add(platoon);
            var squad = SquadOf(faction, home, true, platoon.Id, [.. at.Select(p => (p, 0f))], template: template);
            platoon.SquadId = squad.Id;
            return squad;
        }

        Squad SquadOf(int faction, Vector2 home, bool idle, int platoon, (Vector2 At, float Yaw)[] members, int town = -1, string template = "t")
        {
            var squad = new Squad { Id = World.Squads.NextId(), TemplateId = template, Faction = faction, HomeCentre = home, HomeRadius = 30,
                    PlatoonId = platoon, Town = town };
            World.Squads.Add(squad);
            foreach (var (p, yaw) in members)
            {
                var cold = new Combatant { Name = $"f{faction}-{squad.Members.Count}" }.MakeCold();
                cold.Faction = faction;
                cold.SquadId = squad.Id;
                cold.FactionImportance = 1;   // the most common CHARACTER value: blows on them move their faction's relations
                bool leader = squad.Members.Count == 0;
                var id = World.Characters.Spawn(new CharacterHot
                {
                    Position = new Vector3(p.X, 150, p.Y), Health = 100, MaxSpeed = 60, WalkSpeed = 15, Yaw = yaw,
                    Task = (byte)(idle ? CharacterTask.Idle : leader ? CharacterTask.Wander : CharacterTask.Follow), TaskTime = 1,
                }, cold, 0);
                squad.Members.Add(id);
                if (leader) squad.Leader = id;
            }
            return squad;
        }

        public CharacterId PlayerCharacter(Vector2 at)
        {
            var cold = new Combatant { Name = "player" }.MakeCold();
            cold.Faction = Player;
            cold.IsPlayer = true;
            return World.Characters.Spawn(new CharacterHot { Position = new Vector3(at.X, 150, at.Y), Health = 100, MaxSpeed = 60, WalkSpeed = 15 },
                    cold, 0);
        }

        public bool Fighting(CharacterId id) => World.Characters.Cold(id.Slot)!.InCombat;

        /// <summary>
        /// Puts a character in a squad of its own, its leader: a character without one runs no chooser.
        /// </summary>
        public void Join(CharacterId id)
        {
            var cold = World.Characters.Cold(id.Slot)!;
            var squad = new Squad { Id = World.Squads.NextId(), TemplateId = "t", Faction = cold.Faction, Members = { id }, Leader = id };
            World.Squads.Add(squad);
            cold.SquadId = squad.Id;
        }
    }

    /// <summary>
    /// Catches the dialogue events the systems fire (there is no dialogue system here).
    /// </summary>
    sealed class EventLog : ITickSystem
    {
        public readonly List<Meitou.Simulation.Dialogue.DialogueEvent> Events = [];
        public void Inputs(SimWorld world,
                IReadOnlyList<SimCommand> commands) => Events.AddRange(commands.OfType<Meitou.Simulation.Dialogue.DialogueEvent>());
        public void Hash(ref StateHasher hasher) { }
    }

    /// <summary>
    /// The arena; <paramref name="ai"/> adds the AI (first, as the standard order has it), which runs the squads given goal lists
    /// (<see cref="Lists"/>); <paramref name="flee"/> adds the flee step after the looks and gives the AI the threats (Self preservation).
    /// </summary>
    static Arena Make(ulong seed, int threads, FactionRelations? relations = null, AggroSettings? settings = null, ITickSystem? extra = null,
            bool ai = false, bool flee = false, bool? squadBreak = null,
        GameDatabase? db = null, AiSettings? think = null)
    {
        relations ??= Relations();
        var combat = new CombatSystem(KatanaTechniques(), Constants, BaseGame, BodyOptions.Default, DuelFixture.Lengths,
                new CombatOptions { SelfApproach = false, TickMedical = false, RecordLog = true })
        {
            Relations = relations,
            Deeds = new FactionDeeds(relations),
        };
        var aggro = new AggroSystem(relations, settings ?? new AggroSettings { RecordLog = true });
        var walk = new OpenGroundWalkability((_, _) => 150);
        ITickSystem[] mind = ai ? [new AiSystem(new PopulationData { Db = db ?? new GameDatabase(), Sites = [], Factions = [],
                Relations = relations }, think) { ThreatSource = flee ? combat : null }] : [];
        ITickSystem[] run = flee ? [squadBreak is { } on ? new FleeSystem(relations, combat) { SquadBreak = on } : new FleeSystem(relations,
                combat)] : [];
        var world = new SimWorld(new WorldSettings { Seed = seed, Threads = threads, PublishSnapshots = false, MinPartitionSize = 1 }, walk,
            [.. mind, new PursuitSystem(combat), new MovementSystem(new PathService(walk, true)), new BodySystem(BaseGame), combat,
                    new RetaliationSystem(combat), aggro, .. run, .. extra is null ? Array.Empty<ITickSystem>() : [extra]]);
        return new Arena(world, combat, aggro, relations);
    }

    /// <summary>
    /// Raiders that attack on sight (goal 16) between villagers (hostile), nomads (coexisting), hermits (coexisting from their side) and friends
    /// (allied), each a squad 150 units off, whose minds hold no combat goal (no AI packages). Returns the squads in that order.
    /// </summary>
    static (Arena Arena, Squad Raiders, Squad Villagers, Squad Nomads, Squad Hermits, Squad Friends) Crossroads(ulong seed, int threads)
    {
        var a = Make(seed, threads, ai: true);
        var o = new Vector2(2000, 2000);
        var raiders = a.Squad(Raiders, o, o, o + new Vector2(0, 12));
        Lists(raiders, [Goal(TaskType.AttackEnemies)], [Goal(TaskType.AttackEnemies)]);
        var villagers = a.Squad(Villagers, o + new Vector2(150, 0), o + new Vector2(150, 0), o + new Vector2(160, 10));
        var nomads = a.Squad(Nomads, o + new Vector2(-150, 0), o + new Vector2(-150, 0), o + new Vector2(-160, 10));
        var hermits = a.Squad(Hermits, o + new Vector2(0, 150), o + new Vector2(0, 150));
        var friends = a.Squad(Friends, o + new Vector2(0, -150), o + new Vector2(0, -150));
        return (a, raiders, villagers, nomads, hermits, friends);
    }

    #endregion

    #region Hostile squads

    [Fact]
    public void Hostile_squads_in_sight_fight_and_nobody_else_does()
    {
        var (a, raiders, villagers, nomads, hermits, friends) = Crossroads(3, 1);
        using var _ = a;
        a.World.RunTicks(60);

        // The raiders started it: every logged fight is a raider attacking a villager or a hermit (the hermits list the raiders as coexisting, but
        // attack on sight reads only the looker's own list, FUN_1406b23c0), and both raiders took part (each by its own 16).
        Assert.NotEmpty(a.Aggro.Log);
        Assert.All(a.Aggro.Log, e => { Assert.Equal(Raiders, e.AttackerFaction); Assert.Contains(e.TargetFaction, new[] { Villagers, Hermits }); });
        Assert.All(raiders.Members, m => Assert.True(a.Fighting(m), "both raiders fight"));

        // The attacked answer (retaliation), and nobody touches the nomads or friends.
        a.World.RunTicks(60);

        Assert.Contains(villagers.Members.Concat(hermits.Members), a.Fighting);

        foreach (var m in nomads.Members.Concat(friends.Members)) Assert.False(a.Fighting(m));
        foreach (var e in a.Combat.Log)
        {
            int fa = a.World.Characters.Cold(e.Attacker)!.Faction, fd = a.World.Characters.Cold(e.Defender)!.Faction;

            Assert.True((fa, fd) is (Raiders, Villagers) or (Villagers, Raiders) or (Raiders, Hermits) or (Hermits, Raiders),
                    $"a blow between factions {fa} and {fd}");
        }
    }

    [Fact]
    public void A_war_on_the_player_turns_a_faction_hostile_with_the_games_messages_and_its_people_then_attack()
    {
        using var a = Make(7, 1, ai: true);
        var o = new Vector2(2000, 2000);
        var town = a.Squad(Townsfolk, o, o, o + new Vector2(30, 0));
        var watch = a.Squad(Townsfolk, o + new Vector2(200, 0), o + new Vector2(200, 0));
        Lists(watch, [Goal(TaskType.AttackEnemies)]);
        var me = a.PlayerCharacter(o + new Vector2(60, 60));
        a.World.RunTicks(20);

        Assert.Empty(a.Aggro.Log);   // neutral: 10

        // The order itself changes no relation (the game's relation events come from the blows that land).
        a.World.Commands.Enqueue(new AttackOrder([me], town.Members[0]) { Tick = a.World.Tick });
        a.World.RunTick();

        Assert.Equal(10, a.Relations.Get(Townsfolk, Player));
        Assert.Empty(a.World.TakeMessages());

        // The townsfolk declare war on the player: -35, hostile, and the game's messages.
        PlayerRelations.DeclareWar(a.World, a.Relations, Townsfolk, Player, CharacterId.None);

        Assert.Equal(-35, a.Relations.Get(Townsfolk, Player));
        Assert.Equal(["War breaks out between townsfolk and Nameless", "townsfolk are now hostile towards you"], a.World.TakeMessages());

        // Now another squad of theirs, which nobody attacked, picks the fight with the player by itself (its 16).
        a.World.RunTicks(30);

        Assert.Contains(a.Aggro.Log, e => e.Attacker == watch.Members[0] && e.Target == me);
    }

    #endregion

    #region Chasing and giving up

    /// <summary>
    /// The original's chase give-up (<c>ChaseMode</c>, docs/game/combat.md "Leaving a fight"): a raider chasing a runner that gets out of its sight
    /// and hearing stops once the gate and 24 s without a sense of it have passed, saying event 60 GIVE_UP_CHASE to it; one whose runner stays in
    /// view keeps on.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_chaser_gives_up_a_target_it_no_longer_senses_and_keeps_one_it_sees(bool escapes)
    {
        var log = new EventLog();
        using var a = Make(5, 1, extra: log);
        a.Aggro.Combat = a.Combat;   // as the standard systems wire it: the chase reads the fight target
        var o = new Vector2(2000, 2000);
        var raider = a.SquadOf(Raiders, o, true, (o, 0f)).Members[0];
        var runner = a.PlayerCharacter(o + new Vector2(0, 200));
        a.World.Characters.Cold(runner.Slot)!.Orders |= CharacterOrders.Passive;   // it never turns to fight back
        a.World.Commands.Enqueue(new AttackOrder([raider], runner) { Tick = a.World.Tick });
        a.World.Commands.Enqueue(new MoveOrder([runner], new Vector3(o.X, 150, o.Y + 20000)) { Tick = a.World.Tick });
        a.World.RunTicks(60);

        Assert.True(a.World.Characters.Cold(raider.Slot)!.CombatRunning, "the raider runs after it");

        // Escaping: the runner is put far ahead, beyond any sight or noise range, and is ordered onto the raider: as its attacker it stays a
        // candidate of the raider's target choice
        // (docs/game/combat.md "Target selection"; one that only ran would be dropped at the next choice), so only the give-up lets it go.
        if (escapes)
        {
            a.World.Characters.Place(runner.Slot, new Vector3(o.X, 150, o.Y + 9000), 0);
            a.World.Commands.Enqueue(new AttackOrder([runner], raider) { Tick = a.World.Tick, Picked = true });
        }
        long from = a.World.Tick;

        // Up to the first give-up (the runner, still attacking, is taken on again later), and the two ticks its stop takes.
        for (int k = 0; k < (int)(60 / a.World.TickSeconds) && !log.Events.Any(e => e.Event == 60); k++) a.World.RunTick();
        a.World.RunTicks(2);
        var gaveUp = log.Events.Where(e => e.Event == 60).ToList();
        if (escapes)
        {
            var e = Assert.Single(gaveUp);

            Assert.Equal((raider, runner), (e.Npc, e.Target));

            // 24 s after the last look that sensed it, which came up to one look interval before it vanished.
            float after = (e.Tick - from) * a.World.TickSeconds, look = new AggroSettings().ScanEveryTicks * a.World.TickSeconds;

            Assert.InRange(after, AggroSystem.GiveUpSenseSeconds - look, AggroSystem.GiveUpSenseSeconds + look);
            Assert.NotEqual((byte)CharacterTask.Attack, a.World.Characters.Next[raider.Slot].Task);
        }
        else
        {
            Assert.Empty(gaveUp);
            Assert.Equal((byte)CharacterTask.Attack, a.World.Characters.Next[raider.Slot].Task);
        }
    }

    /// <summary>
    /// The chase lead with solid bodies (docs/game/combat.md "Combat stance", Meitou): a raider faster than its runner passes it beside its track and
    /// lands a blow within a few seconds of catching up, instead of pushing it along or stopping beside it out of reach of its led aim point.
    /// </summary>
    [Fact]
    public void A_faster_chaser_passes_its_runner_and_lands_a_blow()
    {
        using var a = Make(5, 1);
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        var raider = a.SquadOf(Raiders, o, true, (o, 0f)).Members[0];
        var runner = a.PlayerCharacter(o + new Vector2(0, 100));   // dead ahead: the pass must not need a sideways start
        var table = a.World.Characters;
        table.Cold(runner.Slot)!.Orders |= CharacterOrders.Passive;
        table.Cold(runner.Slot)!.SpeedOverride = 55;   // slower than the raider's run
        a.World.Commands.Enqueue(new AttackOrder([raider], runner) { Tick = a.World.Tick });
        a.World.Commands.Enqueue(new MoveOrder([runner], new Vector3(o.X, 150, o.Y + 20000)) { Tick = a.World.Tick });
        long caught = -1;
        for (int k = 0; k < (int)(60 / a.World.TickSeconds); k++)
        {
            a.World.RunTicks(1);
            var d = table.Next[runner.Slot].Position - table.Next[raider.Slot].Position;
            if (caught < 0 && new Vector2(d.X, d.Z).Length() < 20) caught = a.World.Tick;
            if (a.Combat.StateOf(raider) is { AttackSeq: > 0, LastOutcome: BlowOutcome.Hit }) break;
        }

        Assert.True(caught >= 0, "the raider catches up");
        Assert.True(a.Combat.StateOf(raider) is { AttackSeq: > 0, LastOutcome: BlowOutcome.Hit }, "a blow lands");
        Assert.InRange((a.World.Tick - caught) * a.World.TickSeconds, 0, 5);
    }

    #endregion

    #region Holding posts and jobs

    /// <summary>
    /// Raiders (0) and the player's Nameless (1), enemies (the player's relations are in the other side's table).
    /// </summary>
    static FactionRelations OneSided()
    {
        var table = FactionRelations.Build([
            new FactionData { Id = "raiders", Name = "raiders", Relations = new Dictionary<string, int> { ["Nameless"] = -80 } },
            new FactionData { Id = "Nameless", Name = "Nameless", Relations = new Dictionary<string, int>() },
        ]);
        table.PlayerFaction = 1;
        return table;
    }

    /// <summary>
    /// Makes a raider a raiders' slave: it looks for no fight, yet stays a target for the raiders' enemies.
    /// </summary>
    static void Docile(Arena a, CharacterId raider) => (a.World.Characters.Cold(raider.Slot)!.SlaveState,
            a.World.Characters.Cold(raider.Slot)!.SlaveOwner) = (1, 0);

    /// <summary>
    /// Hold (docs/game/combat.md "Fight lifecycle and orders", perception.md "The attack-on-sight tests"): an idle holder attacks on sight only
    /// targets its post test takes, so a raider standing 50 away is left alone while one walking past within 80 of the hold point is attacked.
    /// </summary>
    [Fact]
    public void A_holder_takes_on_a_raider_passing_its_post_but_not_one_standing_off()
    {
        using var a = Make(4, 1, OneSided(), ai: true);
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        var me = a.World.Characters.Spawn(new CharacterHot { Position = new Vector3(o.X, 150, o.Y), Health = 100, MaxSpeed = 60, WalkSpeed = 15 },
            new Combatant { Name = "holder" }.MakeCold(), 0);
        var cold = a.World.Characters.Cold(me.Slot)!;
        (cold.Faction, cold.IsPlayer, cold.Orders, cold.HoldPoint) = (1, true, CharacterOrders.Hold, new Vector3(o.X, 150, o.Y));
        a.Join(me);
        var stander = a.SquadOf(0, o, true, (o + new Vector2(0, 50), MathF.PI)).Members[0];
        Docile(a, stander);
        a.World.RunTicks((int)(3 / a.World.TickSeconds));

        Assert.False(a.Fighting(me), "a raider standing 50 away fails the post test (standing targets within 40 only)");

        // A raider walking across in front, 60 from the hold point at its nearest.
        var walker = a.SquadOf(0, o, true, (o + new Vector2(-300, 60), 0f)).Members[0];
        Docile(a, walker);
        a.World.Characters.Cold(walker.Slot)!.RunSpeed = SpeedMode.Free;   // it runs across: an NPC's own mode is walk
        a.World.Commands.Enqueue(new MoveOrder([walker], new Vector3(o.X + 300, 150, o.Y + 60)) { Tick = a.World.Tick });
        for (int k = 0; k < (int)(10 / a.World.TickSeconds) && !a.Fighting(me); k++) a.World.RunTicks(1);

        Assert.True(a.Fighting(me), "the walker passing within 80 of the hold point is attacked");
        Assert.Equal(walker.Slot, a.Combat.StateOf(me).TargetSlot);
        Assert.NotEqual(stander.Slot, a.Combat.StateOf(me).TargetSlot);
    }

    /// <summary>
    /// Starts a job's standing task (row 87, a job's provenance) for one character at its first slow world.
    /// </summary>
    sealed class JobStarter(Func<CharacterId> who) : ITickSystem
    {
        bool _done;

        public void SlowWorld(SimWorld world)
        {
            if (_done || !world.Characters.TryResolveNext(who(), out int slot)) return;
            _done = true;
            TaskStart.Start(world, slot, new TaskRequest(CharacterTask.Idle, TaskType.OperateMachinery, TaskSource.Job) { Job = 0 });
        }
    }

    /// <summary>
    /// A list job for one character (row 87 in its job list, with a contributor that can always run it), started at its first slow world;
    /// <see cref="Starts"/> counts its starts.
    /// </summary>
    sealed class ListJob(Func<CharacterId> who) : ITickSystem, IJobSource
    {
        bool _done;

        /// <summary>
        /// How often the job was started.
        /// </summary>
        public int Starts;

        public void SlowWorld(SimWorld world)
        {
            if (_done || !world.Characters.TryResolveNext(who(), out int slot)) return;

            _done = true;
            world.Decisions.RegisterJob(TaskType.OperateMachinery, this);
            world.Characters.Cold(slot)!.Jobs.Add(new Meitou.Simulation.Production.PermaJob(TaskType.OperateMachinery, null, default));
            Start(world, slot, 0);
        }

        public DecisionCheck CanRun(SimWorld world, int slot, int k) =>
            world.Characters.Cold(slot)!.Running is { Source: TaskSource.Job } ? DecisionCheck.Runs : DecisionCheck.Run;

        public void Start(SimWorld world, int slot, int k)
        {
            Starts++;
            TaskStart.Start(world, slot, new TaskRequest(CharacterTask.Idle, TaskType.OperateMachinery, TaskSource.Job) { Job = k });
        }
    }

    /// <summary>
    /// An NPC on its list job whose attack goal picks an enemy 800 away takes its plan's Moving step first (docs/game/combat.md "Leaving a
    /// fight"): the think ends the job's task, the next tick starts the walk, and the fight starts once the enemy is within 500, the job started
    /// only once. Catches a fight asked from where the worker stands, and a job's start alternating with the leave.
    /// </summary>
    [Fact]
    public void An_npc_on_a_list_job_leaves_it_and_runs_to_an_enemy_beyond_50_m()
    {
        var worker = CharacterId.None;
        var job = new ListJob(() => worker);
        using var a = Make(16, 1, TownRelations(), extra: job, ai: true);
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        var town = a.FacingSquad(Town, o, o + new Vector2(0, 300), o);
        Lists(town, [Goal(TaskType.AttackEnemies)], [Goal(TaskType.AttackEnemies)]);
        worker = town.Members[0];
        a.World.RunTicks(40);
        var cold = a.World.Characters.Cold(worker.Slot)!;

        Assert.True(cold.Running is { Source: TaskSource.Job }, "on its job's task");

        var bandit = a.FacingSquad(Bandits, o + new Vector2(0, 800), o, o + new Vector2(0, 800)).Members[0];
        for (int t = 0; t < 60 && cold.Running is { Source: TaskSource.Job }; t++) a.World.RunTick();

        Assert.Equal((CharacterTask.Idle, TaskSource.Goal), (cold.Running!.Task, cold.Running!.Source));
        Assert.False(cold.InCombat);

        a.World.RunTick();

        Assert.Equal((CharacterTask.GoTo, TaskSource.Goal, TaskType.AttackEnemies), (cold.Running!.Task, cold.Running!.Source, cold.Running!.Row));

        for (int t = 0; t < 600 && !cold.InCombat; t++)
        {
            a.World.RunTick();

            Assert.False(cold.Running is { Source: TaskSource.Job }, "back on the job before the fight");
        }

        var (mine, theirs) = (a.World.Characters.Next[worker.Slot].Position, a.World.Characters.Next[bandit.Slot].Position);
        Assert.True(cold.InCombat, "the fight starting");
        Assert.Equal(1, job.Starts);
        Assert.InRange(Vector2.Distance(new(mine.X, mine.Z), new(theirs.X, theirs.Z)), 400, 500);
    }

    /// <summary>
    /// Hold's attack on sight is a priority-3 goal, tried before the jobs (docs/game/ai-tasks.md "Precedence"): a holder on a job's task attacks the
    /// raider passing its post, as that goal. Catches a job's task that keeps a holder from attacking on sight.
    /// </summary>
    [Fact]
    public void A_holder_on_a_jobs_task_attacks_on_sight()
    {
        var holder = CharacterId.None;
        using var a = Make(4, 1, OneSided(), extra: new JobStarter(() => holder), ai: true);
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        var me = holder = a.World.Characters.Spawn(new CharacterHot { Position = new Vector3(o.X, 150, o.Y), Health = 100, MaxSpeed = 60,
                WalkSpeed = 15 },
            new Combatant { Name = "holder" }.MakeCold(), 0);
        var cold = a.World.Characters.Cold(me.Slot)!;
        (cold.Faction, cold.IsPlayer, cold.Orders, cold.HoldPoint) = (1, true, CharacterOrders.Hold, new Vector3(o.X, 150, o.Y));
        a.Join(me);
        a.World.RunTicks(2);

        Assert.True(cold.Running is { Source: TaskSource.Job } job && job.Runs(CharacterTask.Idle), "on a job's task");

        var walker = a.SquadOf(0, o, true, (o + new Vector2(-300, 60), 0f)).Members[0];
        Docile(a, walker);
        a.World.Characters.Cold(walker.Slot)!.RunSpeed = SpeedMode.Free;   // it runs across: an NPC's own mode is walk
        a.World.Commands.Enqueue(new MoveOrder([walker], new Vector3(o.X + 300, 150, o.Y + 60)) { Tick = a.World.Tick });
        for (int k = 0; k < (int)(10 / a.World.TickSeconds) && !a.Fighting(me); k++) a.World.RunTicks(1);

        Assert.True(a.Fighting(me), "the holder attacks the walker passing within 80 of its hold point");
        Assert.Equal(walker.Slot, a.Combat.StateOf(me).TargetSlot);
        Assert.Equal(TaskType.AttackEnemies, cold.Running!.Row);
        Assert.Equal(TaskSource.Goal, cold.Running.Source);
    }

    /// <summary>
    /// A villager whose raider goes down keeps its fight (not a picked attack: docs/game/combat.md "Leaving a fight") and takes the other raider, an
    /// enemy of its faction attacking its squad mate; once that one is down too and nobody is left, its fight ends.
    /// </summary>
    [Fact]
    public void A_fighter_whose_target_drops_turns_on_a_mates_attacker_and_stops_when_none_is_left()
    {
        var table = FactionRelations.Build([
            new FactionData { Id = "raiders", Name = "raiders", Relations = new Dictionary<string, int> { ["villagers"] = -80 } },
            new FactionData { Id = "villagers", Name = "villagers", Relations = new Dictionary<string, int> { ["raiders"] = -80 } },
        ]);
        using var a = Make(6, 1, table, ai: true);
        var o = new Vector2(2000, 2000);
        var villagers = a.SquadOf(1, o, true, (o, 0f), (o + new Vector2(40, 0), 0f));
        Lists(villagers, [Goal(TaskType.ProtectOwnSquad)], [Goal(TaskType.ProtectOwnSquad)]);
        var raiders = a.SquadOf(0, o, true, (o + new Vector2(0, 20), MathF.PI), (o + new Vector2(40, 20), MathF.PI));
        CharacterId fighter = villagers.Members[0], mate = villagers.Members[1], first = raiders.Members[0], second = raiders.Members[1];
        a.World.Commands.Enqueue(new AttackOrder([fighter], first) { Tick = a.World.Tick });
        a.World.Commands.Enqueue(new AttackOrder([first], fighter) { Tick = a.World.Tick });
        a.World.Commands.Enqueue(new AttackOrder([second], mate) { Tick = a.World.Tick });
        a.World.RunTicks(30);

        Assert.Equal(first.Slot, a.Combat.StateOf(fighter).TargetSlot);

        a.World.Characters.Cold(first.Slot)!.Medical!.KnockOut(600);
        a.World.RunTicks(5);

        Assert.Equal(second.Slot, a.Combat.StateOf(fighter).TargetSlot);

        a.World.Characters.Cold(second.Slot)!.Medical!.KnockOut(600);
        // The fight ends on the nothing-left test, about a second after the last target drops (a picked attack alone ends with its target).
        a.World.RunTicks((int)(2 / a.World.TickSeconds));

        Assert.False(a.Fighting(fighter), "nobody left: the fight ends");
        Assert.True(a.Combat.StateOf(fighter).TargetSlot < 0);
    }

    /// <summary>
    /// A sense entry's decay (<c>SensoryData::decay</c> FUN_140859010, docs/game/perception.md "Senses"): an entry its looker no longer senses is
    /// dropped 30 sense units (60 s) after the look that last sensed it, 60 units (120 s) while its character is in combat mode.
    /// </summary>
    [Theory, InlineData(false, 60f), InlineData(true, 120f)]
    public void An_entry_no_longer_sensed_is_dropped_after_its_life(bool fighting, float life)
    {
        var aggro = new AggroSystem(Relations(), new AggroSettings { AttackOnSight = false });
        using var world = new SimWorld(new WorldSettings { Seed = 3, Threads = 1, PublishSnapshots = false },
                new OpenGroundWalkability((_, _) => 150), [aggro]);
        CharacterId Spawn(float z)
        {
            var cold = new Combatant().MakeCold();
            cold.Faction = Villagers;
            return world.Characters.Spawn(new CharacterHot { Position = new Vector3(2000, 150, z), Health = 100, MaxSpeed = 60, WalkSpeed = 15 },
                    cold, 0);
        }
        CharacterId looker = Spawn(2000), target = Spawn(2200);   // 200 straight ahead of the looker (yaw 0 faces +Z)
        world.RunTicks(30);
        var senses = aggro.SensesOf(looker.Slot)!;

        Assert.True(senses.Knows(target, now: true), "seen");

        // Out of sight and hearing; in combat mode for the long life (no combat system here, so nothing ends it).
        world.Characters.Cold(target.Slot)!.InCombat = fighting;
        world.Characters.Place(target.Slot, new Vector3(2000, 150, 9000), 0);
        world.RunTicks((int)((life - 5) / world.TickSeconds));

        Assert.True(senses.Knows(target), "kept while its life lasts");
        Assert.False(senses.Knows(target, now: true));

        world.RunTicks((int)(10 / world.TickSeconds));

        Assert.False(senses.Knows(target), "dropped once its life is over");
    }

    #endregion

    #region Downed characters

    /// <summary>
    /// Playing dead (docs/game/ragdolls.md "Playing dead"): a knocked-out raider with a villager in view and no ally lies on once its knockout ends,
    /// and gets up once the villager is down. Catches a downed character's senses fading to zero enemies, so it always read safe and never played
    /// dead.
    /// </summary>
    [Fact]
    public void A_knocked_out_character_plays_dead_while_an_enemy_is_in_view()
    {
        using var a = Make(5, 1, settings: new AggroSettings { AttackOnSight = false });
        var o = new Vector2(2000, 2000);
        var raider = a.Squad(Raiders, o, o).Members[0];
        // straight ahead of the raider (yaw 0 faces +Z)
        var villager = a.Squad(Villagers, o + new Vector2(0, 60), o + new Vector2(0, 60)).Members[0];
        a.World.RunTicks(40);
        var medical = a.World.Characters.Cold(raider.Slot)!.Medical!;
        medical.KnockOut(3f);
        for (int t = 0; t < 2000 && medical.Incapacitated && !medical.PlayingDead; t++) a.World.RunTick();

        Assert.True(medical.PlayingDead, "lies on while the villager is in view");

        a.World.Characters.Cold(villager.Slot)!.Medical!.KnockOut(1000f);
        for (int t = 0; t < 200 && medical.Incapacitated; t++) a.World.RunTick();

        Assert.False(medical.Incapacitated, "gets up once the enemy is down");
    }

    /// <summary>
    /// Playing dead after a coma (docs/game/ragdolls.md "Playing dead"): a player's character downed by a vital part, with a raider in view, lies on
    /// when the part heals. Catches a knockout with no timer ending on the healing tick unasked, from senses faded to zero enemies, so it always
    /// stood up.
    /// </summary>
    [Fact]
    public void A_character_waking_from_a_coma_plays_dead_while_an_enemy_is_in_view()
    {
        using var a = Make(5, 1, settings: new AggroSettings { AttackOnSight = false });
        var o = new Vector2(2000, 2000);
        var mine = a.Squad(Player, o, o).Members[0];
        a.Squad(Raiders, o + new Vector2(0, 60), o + new Vector2(0, 60));   // straight ahead (yaw 0 faces +Z)
        var cold = a.World.Characters.Cold(mine.Slot)!;
        cold.IsPlayer = true;
        a.World.RunTicks(40);

        var medical = cold.Medical!;
        var vital = medical.Parts.First(p => p.IsVital);
        vital.Stun = vital.Flesh + 60;
        a.World.RunTicks(200);

        Assert.True(medical.Incapacitated, "the vital part puts it down");

        vital.Stun = 0;
        for (int t = 0; t < 200 && medical.Incapacitated && !medical.PlayingDead; t++) a.World.RunTick();

        Assert.True(medical.PlayingDead, "lies on while the raider is in view");
    }

    #endregion

    #region Town goals and protection

    static FactionRelations TownRelations() => FactionRelations.Build([
        new FactionData { Id = "town", Name = "town", Relations = new Dictionary<string, int> { ["bandits"] = -80 } },
        new FactionData { Id = "bandits", Name = "bandits", Relations = new Dictionary<string, int>() },
        new FactionData { Id = "drifters", Name = "drifters", Relations = new Dictionary<string, int>() },
    ]);

    /// <summary>
    /// An urgent (priority 3) goal of every hour unless given a window, as an AI package lists it.
    /// </summary>
    static AiGoal Goal(TaskType type, float weight = 1, int start = 0, int end = 100, TaskTargetType target = TaskTargetType.Specific) =>
        new(new AiTask("t", type.ToString(), type, TaskPriority.Urgent, target, TaskEndEvent.Nothing), start, end, weight);

    /// <summary>
    /// Gives a squad one AI package with these role lists (the leader takes the first, the others the second, a member made Squad2 the third), so the
    /// AI (<see cref="Make"/> with ai) runs its members by them.
    /// </summary>
    static void Lists(Squad squad, AiGoal[] leader, AiGoal[]? squadList = null, AiGoal[]? squad2 = null)
    {
        var board = new Blackboard([new(0, new AiPackage { Id = "p", Name = "p", Roles = [squadList ?? [], squad2 ?? [], leader, [], []] })]);
        board.Update();
        squad.Ai = board;
    }

    /// <summary>
    /// Gives the squads given lists their minds (the AI's first serial step), before anyone else is put in the world.
    /// </summary>
    static void Think(Arena a) => a.World.RunTick();

    /// <summary>
    /// A squad shares a sighting, not the attack (docs/simulation.md "Hostility and relations"): a guard that attacks on sight (16) goes for a
    /// bandit, and its mate with no combat goal, which sees the bandit too, never joins. Catches the squad's free mates being dragged into a member's
    /// fight whatever their own goals.
    /// </summary>
    [Fact]
    public void A_passive_npc_never_joins_its_mates_attack()
    {
        using var a = Make(5, 1, TownRelations(), ai: true);
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        var shop = a.SquadOf(Town, o, true, (o, 0f), (o + new Vector2(10, 0), 0f));
        CharacterId guard = shop.Members[0], passive = shop.Members[1];
        Lists(shop, [Goal(TaskType.AttackEnemies)]);
        Think(a);
        var bandit = a.SquadOf(Bandits, o, true, (o + new Vector2(5, 100), MathF.PI)).Members[0];
        for (int k = 0; k < (int)(4 / a.World.TickSeconds); k++)
        {
            a.World.RunTicks(1);

            Assert.False(a.Fighting(passive), $"the Passive mate joined at tick {a.World.Tick}");
        }

        Assert.True(a.Fighting(guard), "the guard attacks the bandit on sight");
        Assert.Equal(bandit.Slot, a.Combat.StateOf(guard).TargetSlot);
    }

    /// <summary>
    /// A shopkeeper defends a squad mate as 143 does (docs/game/ai-tasks.md "Combat goals": a mate holding a target, achieved by 13 against that
    /// mate's foe within 150 of it): its guard runs at a bandit 400 away, and the shopkeeper, who sees it go, joins only once guard and bandit are
    /// within 150 of each other, against that bandit. Catches a protector taking a mate's target anywhere.
    /// </summary>
    [Fact]
    public void A_shopkeeper_defends_its_mate_against_a_foe_within_150_of_it()
    {
        using var a = Make(9, 1, TownRelations(), ai: true);
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        var shop = a.SquadOf(Town, o, true, (o, 0f), (o + new Vector2(10, 0), 0f));
        CharacterId keeper = shop.Members[0], guard = shop.Members[1];
        Lists(shop, [Goal(TaskType.ProtectOwnSquad)], [Goal(TaskType.ProtectOwnSquad)]);
        Think(a);
        var bandit = a.SquadOf(Bandits, o, true, (o + new Vector2(5, 400), MathF.PI)).Members[0];
        a.World.Commands.Enqueue(new AttackOrder([guard], bandit) { Tick = a.World.Tick });
        var table = a.World.Characters;
        float Gap() => Vector2.Distance(new Vector2(table.Previous[guard.Slot].Position.X, table.Previous[guard.Slot].Position.Z),
            new Vector2(table.Previous[bandit.Slot].Position.X, table.Previous[bandit.Slot].Position.Z));
        float gapBefore = Gap();
        for (int k = 0; k < (int)(15 / a.World.TickSeconds) && !a.Fighting(keeper); k++)
        {
            gapBefore = Gap();
            a.World.RunTicks(1);
        }

        Assert.True(a.Fighting(keeper), "the shopkeeper comes to its guard's fight");
        Assert.Equal(bandit.Slot, a.Combat.StateOf(keeper).TargetSlot);
        Assert.True(gapBefore <= RetaliationSystem.ProtectReach + 10, $"it joined with the bandit {gapBefore:0} from the guard");
    }

    static float Gap(SimWorld world, CharacterId x, CharacterId y)
    {
        var p = world.Characters.Previous;
        return Vector2.Distance(new Vector2(p[x.Slot].Position.X, p[x.Slot].Position.Z), new Vector2(p[y.Slot].Position.X, p[y.Slot].Position.Z));
    }

    /// <summary>
    /// Protect allies (15, finder <c>FUN_14099ca10</c> with row 13, docs/game/ai-tasks.md "Combat goals"): a resident of the town (another squad)
    /// runs at a bandit 400 away; a gate guard of the town that senses the resident joins only once the bandit is within 150 of the resident, against
    /// that bandit, and a shop beside it (a shopkeeper with 143, a shop guard with 143 and 34) stays out, since none of its members fights. Catches a
    /// defender joining a fight far from the ally, and a shop joining a battle of its faction that involves none of its members.
    /// </summary>
    [Fact]
    public void A_gate_guard_defends_a_sensed_ally_within_150_of_its_foe_and_a_shop_beside_it_stays_out()
    {
        using var a = Make(12, 1, TownRelations(), ai: true);
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        var shop = a.SquadOf(Town, o, true, (o, 0f), (o + new Vector2(8, 0), 0f));
        Lists(shop, [Goal(TaskType.ProtectOwnSquad)], [Goal(TaskType.ProtectOwnSquad), Goal(TaskType.AttackTroubleMakers)]);
        var gate = a.SquadOf(Town, o, true, (o + new Vector2(-30, 0), 0f));
        Lists(gate, [Goal(TaskType.ProtectAllies)]);
        Think(a);
        CharacterId guard = gate.Members[0];
        var resident = a.SquadOf(Town, o, true, (o + new Vector2(0, 40), 0f)).Members[0];
        var bandit = a.SquadOf(Bandits, o, true, (o + new Vector2(0, 440), MathF.PI)).Members[0];
        a.World.Commands.Enqueue(new AttackOrder([resident], bandit) { Tick = a.World.Tick });
        float gapBefore = Gap(a.World, resident, bandit);
        for (int k = 0; k < (int)(15 / a.World.TickSeconds) && !a.Fighting(guard); k++)
        {
            gapBefore = Gap(a.World, resident, bandit);
            a.World.RunTicks(1);
        }

        Assert.True(a.Fighting(guard), "the gate guard comes to the resident's fight");
        Assert.Equal(bandit.Slot, a.Combat.StateOf(guard).TargetSlot);
        Assert.True(gapBefore <= RetaliationSystem.ProtectReach + 10, $"it joined with the bandit {gapBefore:0} from the resident");

        for (int k = 0; k < (int)(5 / a.World.TickSeconds); k++)
        {
            a.World.RunTicks(1);
            foreach (var m in shop.Members) Assert.False(a.Fighting(m), $"shop member {m.Slot} joined at tick {a.World.Tick}");
        }
    }

    #endregion

    #region Goals and self-defence

    /// <summary>
    /// An attack goal is one goal of the chooser (docs/game/ai-tasks.md "Precedence", "Desire and commitment"): a member whose list holds following
    /// its leader (priority 3 here, weight 1; desire 0.5 x the idle leader's followMe 0.1) and 16 Attack enemies sees a bandit; it attacks only
    /// when 16 outscores the follow (its weight above 0.0625, the follow's 0.05 with its continuity bonus once it runs) and only in 16's hours.
    /// Catches an attack on sight that ignores the goals' weights and hours.
    /// </summary>
    [Theory]
    [InlineData(2f, true, true)]
    [InlineData(0.04f, true, false)]
    [InlineData(2f, false, false)]
    public void An_attack_goal_wins_only_when_it_outscores_the_members_other_goals(float weight, bool inHours, bool attacks)
    {
        using var a = Make(14, 1, TownRelations(), ai: true);
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        var squad = a.SquadOf(Town, o, true, (o, 0f), (o + new Vector2(10, 0), 0f));
        CharacterId member = squad.Members[1];
        int hour = a.World.Hour;
        var (start, end) = inHours ? (0, 100) : ((hour + 6) % 24, (hour + 8) % 24);
        Lists(squad, [], [Goal(TaskType.FollowSquadleader, target: TaskTargetType.Leader), Goal(TaskType.AttackEnemies, weight, start, end)]);
        Think(a);
        var bandit = a.SquadOf(Bandits, o, true, (o + new Vector2(5, 200), MathF.PI)).Members[0];
        a.World.RunTicks((int)(4 / a.World.TickSeconds));

        Assert.Equal(attacks, a.Fighting(member));

        if (attacks) Assert.Equal(bandit.Slot, a.Combat.StateOf(member).TargetSlot);
        else Assert.Equal(TaskType.FollowSquadleader, a.World.Characters.Cold(member.Slot)!.Ai!.Goal!.Task.Type);

        Assert.False(a.Fighting(squad.Members[0]), "the leader has no combat goal");
    }

    /// <summary>
    /// A fight is a plan step of its combat goal (docs/game/ai-tasks.md "Combat goals"): a member that attacks a bandit on sight (16) keeps the one fight
    /// across its thinks while it runs at it (one start, the fight's start tick unchanged), and once its lists make following its leader outscore the
    /// attack (16 at 0.02, x1.25 as the current goal, against the follow's 0.05: weight 1 x desire 0.5 x the idle leader's followMe 0.1), the chooser
    /// takes it out of the fight to follow.
    /// Catches a fight started again at every think, and a fighter that never thinks.
    /// </summary>
    [Fact]
    public void A_fight_goal_runs_on_across_thinks_and_a_higher_goal_takes_the_fighter_out_of_it()
    {
        using var a = Make(17, 1, TownRelations(), ai: true);
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        // The leader stands between the member and the bandit, so the member following it faces the bandit (an NPC squad shares no sightings).
        var squad = a.SquadOf(Town, o, true, (o + new Vector2(0, 10), 0f), (o, 0f));
        CharacterId member = squad.Members[1];
        var follow = Goal(TaskType.FollowSquadleader, 1f, target: TaskTargetType.Leader);
        Lists(squad, [], [follow, Goal(TaskType.AttackEnemies)]);
        Think(a);

        // A bandit that cannot strike back (no fighter), far enough that the run at it outlasts several thinks.
        var bandit = a.SquadOf(Bandits, o, true, (o + new Vector2(5, 400), MathF.PI)).Members[0];
        var table = a.World.Characters;
        table.Cold(bandit.Slot)!.Fighter = null;
        for (int k = 0; k < (int)(4 / a.World.TickSeconds) && !a.Fighting(member); k++) a.World.RunTicks(1);

        Assert.True(a.Fighting(member), "it attacks the bandit on sight");

        long from = table.Cold(member.Slot)!.Running!.Tick;
        for (int k = 0; k < 4 * 15; k++)
        {
            a.World.RunTicks(1);

            Assert.True(a.Fighting(member), $"its fight ended at tick {a.World.Tick}");
            Assert.Equal(from, table.Cold(member.Slot)!.Running!.Tick);
        }

        Assert.Single(a.Aggro.Log, e => e.Attacker == member);

        Lists(squad, [], [follow, Goal(TaskType.AttackEnemies, 0.02f)]);
        a.World.RunTicks(2 * 15);

        Assert.False(a.Fighting(member), "the follow outscores the attack");
        Assert.Equal(TaskType.FollowSquadleader, table.Cold(member.Slot)!.Ai!.Goal!.Task.Type);
    }

    /// <summary>
    /// An NPC defends itself by 32 Self preservation in the chooser (docs/game/ai-tasks.md "Combat goals": desire 1 within 40, plan 13 on its own
    /// attacker): a member with no combat goal that already senses a bandit is attacked by it; the alert puts the bandit on its threats list at once,
    /// so its next think takes 32 and the serial step starts the fight two ticks after the alert, a fight the AI holds across its thinks. Catches the
    /// old engine answer outside the chooser, and a threats list stale until the next look (32 at 0, the fight never started or dropped).
    /// </summary>
    [Fact]
    public void An_attacked_npc_fights_back_by_self_preservation_in_the_chooser()
    {
        using var a = Make(23, 1, TownRelations(), ai: true);
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        var squad = a.SquadOf(Town, o, true, (o, 0f), (o + new Vector2(10, 0), 0f));
        CharacterId member = squad.Members[1];
        Lists(squad, [], [Goal(TaskType.FollowSquadleader, 0.5f, target: TaskTargetType.Leader)]);
        Think(a);
        a.World.RunTicks(2 * 15);   // it walks to its formation slot and stops there
        var table = a.World.Characters;
        var bandit = a.SquadOf(Bandits, o, true, InFrontOf(table.Previous[member.Slot], 30)).Members[0];
        a.World.RunTicks(2 * 15 + 5);   // its looks have sensed the bandit (an entry before the attack); its next look is 10 ticks off

        Assert.True(a.Aggro.SensesOf(member.Slot)!.IndexOf(bandit.Slot, bandit.Generation) >= 0, "the bandit is sensed before the attack");
        Assert.False(a.Fighting(member));

        a.World.Commands.Enqueue(new AttackOrder([bandit], member) { Tick = a.World.Tick });
        a.World.RunTicks(3);   // the order and the alert, the think, the fight's start
        var cold = table.Cold(member.Slot)!;

        Assert.True(a.Fighting(member), "it fights back two ticks after the alert");
        Assert.Equal(bandit.Slot, a.Combat.StateOf(member).TargetSlot);
        Assert.Equal(TaskType.SelfPreservation, cold.Ai!.Goal!.Task.Type);
        Assert.Equal(TaskType.AttackAttackersOf, cold.Ai.Step);

        long from = cold.Running!.Tick;

        Assert.Equal(from, cold.Ai.FightFrom);

        for (int k = 0; k < 3 * 15 && !table.Cold(bandit.Slot)!.Medical!.Incapacitated; k++)
        {
            a.World.RunTicks(1);

            Assert.True(a.Fighting(member), $"its fight ended at tick {a.World.Tick}");
            Assert.Equal(from, cold.Running!.Tick);
        }
    }

    /// <summary>
    /// A spot <paramref name="distance"/> ahead of a character, facing it.
    /// </summary>
    static (Vector2 At, float Yaw) InFrontOf(in CharacterHot c, float distance)
    {
        var ahead = new Vector2(StrictMathF.Sin(c.Yaw), StrictMathF.Cos(c.Yaw));
        var at = new Vector2(c.Position.X, c.Position.Z) + distance * ahead;

        return (at, c.Yaw + MathF.PI);
    }

    /// <summary>
    /// Self preservation competes with the other priority-3 goals by its desire (<c>FUN_140599d20</c>: 0.7 with an attacker within 181.7, 1 within 40): a
    /// member following its leader at weight 12 (desire 0.5 x the idle leader's followMe 0.1, x1.25 as the current goal and x1.25 again as a
    /// never-finishing one under 1, <c>FUN_14050df10</c>: 0.94) keeps following while the bandit that attacks it runs in from 250, and fights it once
    /// the bandit is within 40. The bandit starts beyond 181.7: its targeting alert asks the goal-clearing replan (<c>FUN_140999f00</c>, docs/game/
    /// combat.md "Being targeted"), which takes the follow's x1.25s (0.6 against 0.7 at 120), and there 32 wants nothing.
    /// Catches a self-defence at any distance whatever the other goals, and one that never outranks a goal above 0.7.
    /// </summary>
    [Fact]
    public void A_higher_goal_yields_to_self_preservation_only_once_the_attacker_is_within_40()
    {
        using var a = Make(24, 1, TownRelations(), ai: true);
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        var squad = a.SquadOf(Town, o, true, (o, 0f), (o + new Vector2(10, 0), 0f));
        CharacterId member = squad.Members[1];
        Lists(squad, [], [Goal(TaskType.FollowSquadleader, 12f, target: TaskTargetType.Leader)]);
        Think(a);
        var bandit = a.SquadOf(Bandits, o, true, (o + new Vector2(10, 250), MathF.PI)).Members[0];
        a.World.RunTicks(15);
        var table = a.World.Characters;
        a.World.Commands.Enqueue(new AttackOrder([bandit], member) { Tick = a.World.Tick });
        float Gap() => Vector2.Distance(new(table.Previous[member.Slot].Position.X, table.Previous[member.Slot].Position.Z),
                new(table.Previous[bandit.Slot].Position.X, table.Previous[bandit.Slot].Position.Z));
        long near = -1;
        for (int k = 0; k < (int)(8 / a.World.TickSeconds) && !a.Fighting(member); k++)
        {
            a.World.RunTicks(1);
            if (near < 0 && Gap() <= RetaliationSystem.ImmediateReach) near = a.World.Tick;
            if (Gap() > RetaliationSystem.ImmediateReach + 5)

                Assert.False(a.Fighting(member), $"it fought back from {Gap():0} at tick {a.World.Tick}");
        }

        Assert.True(near >= 0, "the bandit came within 40");
        Assert.True(a.Fighting(member), "it fights back within 40");
        Assert.InRange(a.World.Tick - near, 0, 15 + 3);
        Assert.Equal(TaskType.SelfPreservation, table.Cold(member.Slot)!.Ai!.Goal!.Task.Type);
    }

    /// <summary>
    /// The attacker's targeting alert asks the goal-clearing replan at any distance (<c>FUN_140999f00</c>, docs/game/combat.md "Being targeted"), which
    /// takes the follow's two x1.25 continuity factors (0.6 against Self preservation's 0.7 at 120, <c>FUN_140599d20</c>): a member following its
    /// leader at weight 12 that a bandit targets from 120 fights back three ticks after the order (the order and alert, the think, the fight's
    /// start), with the bandit still beyond 110, far from the 40 where 32 outranks the follow on its own. Catches an alert that no longer clears the
    /// current goal, so the follow keeps its 0.94 until the bandit is within 40.
    /// </summary>
    [Fact]
    public void An_npc_attacked_from_120_while_it_follows_fights_back_at_once()
    {
        using var a = Make(24, 1, TownRelations(), ai: true);
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        var squad = a.SquadOf(Town, o, true, (o, 0f), (o + new Vector2(10, 0), 0f));
        CharacterId member = squad.Members[1];
        Lists(squad, [], [Goal(TaskType.FollowSquadleader, 12f, target: TaskTargetType.Leader)]);
        Think(a);
        var bandit = a.SquadOf(Bandits, o, true, (o + new Vector2(10, 120), MathF.PI)).Members[0];
        a.World.RunTicks(15);
        var table = a.World.Characters;

        Assert.Equal(TaskType.FollowSquadleader, table.Cold(member.Slot)!.Ai!.Goal!.Task.Type);

        a.World.Commands.Enqueue(new AttackOrder([bandit], member) { Tick = a.World.Tick });
        long ordered = a.World.Tick;
        for (int k = 0; k < 15 && !a.Fighting(member); k++) a.World.RunTicks(1);

        Assert.True(a.Fighting(member), "it fights back within half a second of the order");
        Assert.InRange(a.World.Tick - ordered, 0, 3);
        Assert.True(Gap(table, member, bandit) > 110, $"it fought back only from {Gap(table, member, bandit):0}");
        Assert.Equal(TaskType.SelfPreservation, table.Cold(member.Slot)!.Ai!.Goal!.Task.Type);
    }

    /// <summary>
    /// The ground distance between two characters at the last tick's positions.
    /// </summary>
    static float Gap(CharacterTable table, CharacterId one, CharacterId other)
    {
        var p = table.Previous[one.Slot].Position;
        var q = table.Previous[other.Slot].Position;
        return Vector2.Distance(new(p.X, p.Z), new(q.X, q.Z));
    }

    /// <summary>
    /// A crossbowman shooting from 400, beyond Self preservation's 181.7 (desire 0, <c>FUN_140599d20</c>), is not fought back by an NPC whose lists
    /// hold no combat goal: nothing in its chooser covers it (the original's too, docs/game/combat.md "Self-defence"). Nor through 143 Protect close
    /// allies: its finder counts the holder itself (<c>FUN_14099d510</c>), but its desire is AI slot 14 <c>FUN_140599b90</c>, which asks 15's finder
    /// <c>FUN_14099ca10</c>: sensed allies only, and the mate beside it is under no threat, so the desire is 0 and the finder is not asked. Catches
    /// the old engine answer at any distance, and a 143 weighed at 1.
    /// </summary>
    [Theory, InlineData(false), InlineData(true)]
    public void A_shooter_beyond_self_preservations_reach_is_fought_back_only_through_another_goal(bool protects)
    {
        using var a = Make(25, 1, TownRelations(), ai: true);
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        var squad = a.SquadOf(Town, o, true, (o, 0f), (o + new Vector2(10, 0), 0f));
        CharacterId member = squad.Members[1];
        Lists(squad, [], protects ? [Goal(TaskType.ProtectOwnSquad)] : []);
        Think(a);
        var table = a.World.Characters;
        var shooter = table.Spawn(new CharacterHot { Position = new Vector3(o.X + 10, 150, o.Y + 400), Health = 100, Yaw = MathF.PI },
                RangedTests.Shooter(100, 100, 30, Bandits), 0);
        a.World.Commands.Enqueue(new AttackOrder([shooter], member) { Tick = a.World.Tick });
        bool shot = false;
        for (int k = 0; k < (int)(6 / a.World.TickSeconds) && !a.Fighting(member); k++)
        {
            a.World.RunTicks(1);
            shot |= a.Combat.ProjectilesFired > 0;
        }

        Assert.True(a.Combat.StateOf(shooter).Ranged, "it shoots");
        Assert.True(shot, "it was shot at");
        Assert.False(a.Fighting(member));

        var goal = table.Cold(member.Slot)!.Ai!.Goal?.Task.Type;
        Assert.NotEqual(TaskType.SelfPreservation, goal);
        if (protects) Assert.NotEqual(TaskType.ProtectOwnSquad, goal);
    }

    /// <summary>
    /// The self-defence scenarios (melee attacks on AI-run members, a shooter on another) hash the same at 1, 4 and 16 threads.
    /// </summary>
    [Fact]
    public void Self_defence_in_the_chooser_hashes_the_same_at_1_4_and_16_threads()
    {
        static List<ulong> Run(int threads)
        {
            using var a = Make(26, threads, TownRelations(), ai: true);
            a.Aggro.Combat = a.Combat;
            var o = new Vector2(2000, 2000);
            var squad = a.SquadOf(Town, o, true, (o, 0f), (o + new Vector2(10, 0), 0f), (o + new Vector2(-10, 0), 0f));
            Lists(squad, [], [Goal(TaskType.FollowSquadleader, 0.5f, target: TaskTargetType.Leader)]);
            Think(a);
            var bandits = a.SquadOf(Bandits, o, true, (o + new Vector2(10, 60), MathF.PI), (o + new Vector2(-10, 90), MathF.PI));
            var shooter = a.World.Characters.Spawn(new CharacterHot { Position = new Vector3(o.X, 150, o.Y + 150), Health = 100, Yaw = MathF.PI },
                    RangedTests.Shooter(100, 100, 30, Bandits), 0);
            a.World.Commands.Enqueue(new AttackOrder([bandits.Members[0]], squad.Members[1]) { Tick = a.World.Tick });
            a.World.Commands.Enqueue(new AttackOrder([bandits.Members[1]], squad.Members[0]) { Tick = a.World.Tick });
            a.World.Commands.Enqueue(new AttackOrder([shooter], squad.Members[2]) { Tick = a.World.Tick });
            var hashes = new List<ulong>();
            var defended = new bool[squad.Members.Count];
            foreach (int ticks in new[] { 10, 50, 180 })
            {
                for (int t = 0; t < ticks; t++)
                {
                    a.World.RunTicks(1);
                    for (int k = 0; k < defended.Length; k++) defended[k] |= a.Fighting(squad.Members[k]);
                }

                hashes.Add(a.World.StateHash());
            }

            Assert.All(defended, d => Assert.True(d, "each member defends itself"));

            return hashes;
        }
        var one = Run(1);

        Assert.Equal(one, Run(4));
        Assert.Equal(one, Run(16));
    }

    /// <summary>
    /// A crime's push alone (<c>Character::attackTarget</c> <c>FUN_1405cb0a0</c>, <see cref="Meitou.Simulation.Crime.CrimeSystem"/>'s
    /// AttackTarget: the culprit on the threats list, which the sense pass clears before any chooser reads it) puts nobody on the list 32 Self
    /// preservation's scorer reads (<c>FUN_14050df10</c>, docs/game/ai-tasks.md "Combat goals"), so a crippled NPC pushed against a culprit that
    /// does not fight it has no 32 and stays put. Catches 32 planned on the push, whose [35, 32] crawled the crippled victim away.
    /// </summary>
    [Fact]
    public void A_crippled_npc_put_in_danger_by_a_crime_push_alone_stays_put()
    {
        using var a = Make(23, 1, TownRelations(), ai: true, flee: true);
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        var squad = a.SquadOf(Town, o, true, (o, 0f));
        Lists(squad, []);
        var victim = squad.Members[0];
        var culprit = a.SquadOf(Drifters, o, true, (o + new Vector2(10, 0), 0f)).Members[0];
        var cold = a.World.Characters.Cold(victim.Slot)!;
        cold.Medical!.Parts[RLeg].Limb = LimbState.Stump;
        cold.Medical.Tick(1e-4f, Context());
        a.World.RunTicks(30);

        Assert.True(cold.Medical.Crawling, "crippled");

        var at = a.World.Characters.Next[victim.Slot].Position;
        a.Aggro.Threaten(a.World, victim.Slot, culprit.Slot);

        Assert.Contains(culprit, a.Aggro.SensesOf(victim.Slot)!.Pushes(a.World.Tick));

        DecisionSystem.Request(cold);
        cold.Ai!.Replan = true;
        for (int t = 0; t < 120; t++)
        {
            a.World.RunTicks(1);

            Assert.False(cold.Fleeing, $"running away at tick {t}");
            Assert.NotEqual(TaskType.SelfPreservation, cold.Ai!.Goal?.Task.Type);
        }

        Assert.InRange(Vector3.Distance(at, a.World.Characters.Next[victim.Slot].Position), 0, 0.5f);
    }

    #endregion

    #region Roaming squads

    /// <summary>
    /// Two AI packages, "210-t" with 16 Attacking enemies and "211-t" with 143 Protect close allies, for every role, all hours, weight 1, and the
    /// squad templates "220-t" and "221-t" that list them.
    /// </summary>
    static GameDatabase RoamingPackages()
    {
        Meitou.Data.Fcs.FcsRecord Task(string id, TaskType type)
        {
            var r = SyntheticTown.Rec(id, Data.Fcs.FcsRecordType.AiTask, type.ToString());
            (r.Ints["enum"], r.Ints["classification"], r.Ints["targeting"], r.Ints["ending"]) = ((int)type, (int)TaskPriority.Urgent, 0, 0);
            return r;
        }
        Meitou.Data.Fcs.FcsRecord Package(string id, string task)
        {
            var r = SyntheticTown.Rec(id, Data.Fcs.FcsRecordType.AiPackage, id);
            r.References["Leader AI Goals"] = [SyntheticTown.Ref(task, 0, 100, 0)];
            r.References["Squad AI Goals"] = [SyntheticTown.Ref(task, 0, 100, 0)];
            return r;
        }
        Meitou.Data.Fcs.FcsRecord Template(string id, string package)
        {
            var r = SyntheticTown.Rec(id, Data.Fcs.FcsRecordType.SquadTemplate, id);
            r.References["AI packages"] = [SyntheticTown.Ref(package, 0)];
            return r;
        }
        var file = new Meitou.Data.Fcs.FcsFile();
        file.Records.AddRange([Task("200-t", TaskType.AttackEnemies), Task("201-t", TaskType.ProtectOwnSquad), Package("210-t", "200-t"),
                Package("211-t", "201-t"), Template("220-t", "210-t"), Template("221-t", "211-t")]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        return db;
    }

    /// <summary>
    /// A roaming squad's members run the full minds of its template's package (docs/simulation.md "AI": every character has goals, <c>setupAI</c>;
    /// every platoon has a blackboard, <c>FUN_1405112b0</c>): of two roaming squads of the town that see a bandit, the one whose package lists 16
    /// attacks it, the one whose package lists only 143 does not, and a member whose mind was dropped (as trade or recruitment do) gets one again.
    /// Catches the old stance-blind rule (attack on sight by the relations alone) for roaming squads.
    /// </summary>
    [Fact]
    public void A_roaming_squad_attacks_on_sight_only_by_its_packages_attack_goal()
    {
        using var a = Make(21, 1, TownRelations(), ai: true, db: RoamingPackages());
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        var hunters = a.Roamers(Town, "220-t", o, o + new Vector2(-40, 0), o + new Vector2(-30, 0));
        var traders = a.Roamers(Town, "221-t", o, o + new Vector2(30, 0), o + new Vector2(40, 0));
        Think(a);
        var table = a.World.Characters;
        string? PackageOf(CharacterId m) => table.Cold(m.Slot)!.Ai?.Squad.Ai?.Current?.Id;

        Assert.All(hunters.Members, m => Assert.Equal("210-t", PackageOf(m)));
        Assert.All(traders.Members, m => Assert.Equal("211-t", PackageOf(m)));

        table.Cold(hunters.Members[1].Slot)!.Ai = null;
        var bandit = a.SquadOf(Bandits, o, true, (o + new Vector2(0, 150), MathF.PI)).Members[0];
        for (int k = 0; k < (int)(4 / a.World.TickSeconds) && !hunters.Members.All(a.Fighting); k++)
        {
            a.World.RunTicks(1);

            Assert.All(traders.Members, m => Assert.False(a.Fighting(m), $"a 143-only roamer attacked at tick {a.World.Tick}"));
        }

        Assert.All(hunters.Members, m => Assert.Equal(bandit.Slot, a.Combat.StateOf(m).TargetSlot));
        Assert.Equal("210-t", PackageOf(hunters.Members[1]));   // the dropped mind is made again, of its squad's package
    }

    /// <summary>
    /// A squad whose template lists no AI packages has only the goals every character has (<c>setupAI</c>: 14, 32 and its race's, none of which
    /// attacks here): it starts no fight with an enemy in sight, the attacked member fights back (32), and its mate, with no 143, keeps out. Catches
    /// the old rule for squads without packages (attack on sight and the squad's join by relations).
    /// </summary>
    [Fact]
    public void A_squad_without_packages_starts_no_fight_and_only_the_attacked_member_answers()
    {
        using var a = Make(22, 1, TownRelations(), ai: true);
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        var folk = a.SquadOf(Town, o, true, (o, 0f), (o + new Vector2(10, 0), 0f));
        Think(a);
        var bandit = a.SquadOf(Bandits, o, true, (o + new Vector2(5, 60), MathF.PI)).Members[0];
        a.World.RunTicks((int)(2 / a.World.TickSeconds));

        Assert.True(a.World.Characters.Cold(folk.Members[0].Slot)!.Ai is { Squad.Ai.Current: null }, "a full mind on a blackboard of no package");
        Assert.All(folk.Members, m => Assert.False(a.Fighting(m), "no attack on sight"));

        a.World.Commands.Enqueue(new AttackOrder([bandit], folk.Members[0]) { Tick = a.World.Tick });
        a.World.RunTicks((int)(3 / a.World.TickSeconds));

        Assert.True(a.Fighting(folk.Members[0]), "the attacked member fights back");
        Assert.Equal(bandit.Slot, a.Combat.StateOf(folk.Members[0]).TargetSlot);
        Assert.False(a.Fighting(folk.Members[1]), "the mate keeps out");
    }

    #endregion

    #region Town fight hashes

    /// <summary>
    /// NPC combat goals in a running fight: a town squad that attacks on sight (16) and protects its own (143), a gate guard squad that protects
    /// allies (15) beside it, and a bandit squad
    /// without an AI that only answers; pinned in <see cref="GoldenHashTests"/> (with the 1, 4 and 16 thread agreement).
    /// </summary>
    internal static List<ulong> GoalFightHashes(int threads)
    {
        using var a = Make(16, threads, TownRelations(), ai: true);
        a.Aggro.Combat = a.Combat;
        var o = new Vector2(2000, 2000);
        var town = a.FacingSquad(Town, o, o + new Vector2(0, 300), o, o + new Vector2(12, 0), o + new Vector2(-12, 0));
        Lists(town, [Goal(TaskType.AttackEnemies), Goal(TaskType.ProtectOwnSquad)],
                [Goal(TaskType.ProtectOwnSquad), Goal(TaskType.TerritorialAggressionButDontLeaveHome)]);
        var gate = a.FacingSquad(Town, o, o + new Vector2(0, 300), o + new Vector2(-60, 0), o + new Vector2(-70, 10));
        Lists(gate, [Goal(TaskType.ProtectAllies)], [Goal(TaskType.ProtectAllies)]);
        a.World.RunTick();
        var bandits = a.FacingSquad(Bandits, o + new Vector2(0, 250), o, o + new Vector2(0, 250), o + new Vector2(15, 260),
                o + new Vector2(-15, 260));
        a.FacingSquad(Drifters, o + new Vector2(300, 0), o, o + new Vector2(300, 0));
        var hashes = new List<ulong>();
        foreach (int target in new[] { 30, 120, 400, 900 })
        {
            a.World.RunTicks(target - (int)a.World.Tick);
            hashes.Add(a.World.StateHash());
        }

        // The scenario covers what it is for: an attack on sight, a mate's protection and an ally's, all by the goals.
        Assert.Contains(a.Aggro.Log, e => e.Attacker == town.Members[0]);
        Assert.Contains(a.Aggro.Log, e => e.Attacker != town.Members[0] && town.Members.Contains(e.Attacker));
        Assert.Contains(a.Aggro.Log, e => gate.Members.Contains(e.Attacker));

        return hashes;
    }

    #endregion

    #region Crossroads fight hashes

    /// <summary>
    /// The crossroads with a player character among the raiders who then assaults a villager; pinned in <see cref="GoldenHashTests"/>.
    /// </summary>
    internal static List<ulong> Hashes(int threads)
    {
        var (a, _, _, _, _, _) = Crossroads(11, threads);
        using var owned = a;

        // A player character close to the raiders, who hate the player: it is attacked and defends itself; at tick 120 it is ordered onto a villager,
        // an assault on the villagers.
        var me = a.PlayerCharacter(new Vector2(2000, 2080));
        var hashes = new List<ulong>();
        foreach (int target in new[] { 1, 30, 120, 400, 900 })
        {
            a.World.RunTicks(target - (int)a.World.Tick);
            if (target == 120)
                a.World.Commands.Enqueue(new AttackOrder([me],
                        a.World.Squads.All.First(s => s.Faction == Villagers).Members[0]) { Tick = a.World.Tick });
            hashes.Add(a.World.StateHash());
        }
        var seen = (RelationChanges: a.Relations.Changes, a.Aggro.Started, Blows: a.Combat.Log.Count);

        // The scenario covers what it is for: fights started by hostility, blows, and relations changed by the blows (so the table is hashed).
        Assert.True(seen.RelationChanges > 0 && seen.Started > 0 && seen.Blows > 0, $"{seen}");
        Assert.NotEqual(hashes[^1], hashes[^2]);

        return hashes;
    }

    #endregion
}
