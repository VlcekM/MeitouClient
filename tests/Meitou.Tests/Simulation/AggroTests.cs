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
    #endregion
    #region Chasing and giving up
    #endregion
    #region Holding posts and jobs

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

    #endregion
    #region Downed characters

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

    static float Gap(SimWorld world, CharacterId x, CharacterId y)
    {
        var p = world.Characters.Previous;
        return Vector2.Distance(new Vector2(p[x.Slot].Position.X, p[x.Slot].Position.Z), new Vector2(p[y.Slot].Position.X, p[y.Slot].Position.Z));
    }

    #endregion
    #region Goals and self-defence

    /// <summary>
    /// The ground distance between two characters at the last tick's positions.
    /// </summary>
    static float Gap(CharacterTable table, CharacterId one, CharacterId other)
    {
        var p = table.Previous[one.Slot].Position;
        var q = table.Previous[other.Slot].Position;
        return Vector2.Distance(new(p.X, p.Z), new(q.X, q.Z));
    }

    #endregion
    #region Roaming squads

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
    /// Contested sneaking (docs/game/perception.md "Contested sneaking"): a raider sneaking right behind the player's character fills its spot meter
    /// within the original's 2 s (its all-round sight); marked contested by a mod, it stays behind the character's view cone and is never spotted.
    /// </summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void A_contested_sneaker_behind_a_player_character_stays_unspotted(bool contested, bool spotted)
    {
        using var a = Make(5, 1);
        var me = a.PlayerCharacter(new Vector2(2000, 2000));
        var raiders = a.SquadOf(Raiders, new Vector2(2000, 1900), true, (new Vector2(2000, 1900), 0f));
        var sneaker = raiders.Members[0];
        var cold = a.World.Characters.Cold(sneaker.Slot)!;
        cold.Orders |= CharacterOrders.Sneak;
        cold.ContestedSneak = contested;

        a.World.RunTicks(150);

        Assert.Equal(spotted, a.Aggro.Spotted(me.Slot, sneaker));
    }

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
