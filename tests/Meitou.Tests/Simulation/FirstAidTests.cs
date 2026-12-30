using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.FirstAid;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Perception;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;
using static Meitou.Tests.Bodies.BodyFixtures;

namespace Meitou.Tests.Simulation;

/// <summary>
/// First aid and resting in play: the treatment rate and kit drain against the doc, a medic walking up and treating, and determinism.
/// </summary>
public class FirstAidTests
{
    const float KitQuality = 40, KitCharges = 400, SplintQuality = 20;

    // ------------------------------------------------------------------ the formulas (docs/game/character-stats.md "First aid, medkits and robot
    // repair")

    [Fact]
    public void The_treatment_rate_the_kit_drain_and_splinting_follow_the_documented_formulas()
    {
        var c = BaseGame;   // medic speed mult 3, robot medic speed mult 0.33, medkit drain 1 / 99 = 2 / 0.1 after the loader's scaling

        // lerp(1, 15, min(skill, quality) x 0.01) x medic speed mult: skill 50 with a quality 40 kit is limited by the kit (t = 0.4).
        Assert.Equal((1 + 14 * 0.4f) * 3, MedicalState.TreatmentRate(c, 50, 40, false), 4);
        Assert.Equal((1 + 14 * 0.4f) * 3, MedicalState.TreatmentRate(c, 90, 40, false), 4);     // a better medic gains nothing from a poor kit
        Assert.Equal((1 + 14 * 0.4f) * 3, MedicalState.TreatmentRate(c, 40, 100, false), 4);    // nor a better kit from a poor medic
        Assert.Equal(3f, MedicalState.TreatmentRate(c, 0, 100, false), 4);                      // t = 0: 1 x 3
        Assert.Equal(45f, MedicalState.TreatmentRate(c, 100, 100, false), 4);                   // t = 1: 15 x 3
        Assert.Equal(45f * 0.33f, MedicalState.TreatmentRate(c, 100, 100, true), 4);            // a robot kit is slower

        // lerp(medkit drain 99, medkit drain 1, (100 - skill) / 100) x dt: an expert uses a kit 20 times slower than a beginner.
        Assert.Equal(1.05f * 2, MedicalState.KitDrain(c, 50, 2, false), 4);
        Assert.Equal(2f, MedicalState.KitDrain(c, 0, 1, false), 4);
        Assert.Equal(0.1f, MedicalState.KitDrain(c, 100, 1, false), 4);
        Assert.Equal(20f, MedicalState.KitDrain(c, 0, 1, false) / MedicalState.KitDrain(c, 100, 1, false), 3);
        Assert.Equal(2 * 0.33f, MedicalState.KitDrain(c, 0, 1, true), 4);

        // docs/game/character-stats.md "Splints": a broken right leg, h = -20 with 60 bandaged.
        var m = Healthy();
        var leg = m.Parts[RLeg];
        leg.Flesh = -20;
        leg.Bandage = 60;

        Assert.True(m.NeedsSplint(Human, 50));                // rig 0 < b, (h - s + rig) x 1.05 < 50, rig + 1 < trunc(50)
        Assert.False(m.NeedsSplint(Human, 1));                // rig + 1 < trunc(X) fails

        // Splint Kit quality 20, medic 50: t = 20 x 0.01f, just under 0.2, so the cap 1 - trunc(t x -100) is 20; rate lerp(1, 15, t) x medic speed
        // mult 3 = 11.4 per unit of dt.
        var ctx = Context();

        Assert.Equal(11.4f, m.Splint(1, 50, 20, ctx), 3);
        Assert.Equal(11.4f, leg.Rig, 3);
        Assert.Equal(20 - 11.4f, m.Splint(1, 50, 20, ctx), 3); // clamped to the cap
        Assert.Equal(20f, leg.Rig, 3);
        Assert.Equal(0f, m.Splint(1, 50, 20, ctx));           // nothing else to splint
        Assert.False(leg.IsDown);                             // h - s + rig = 0: the leg holds again

        // rig never passes s + b: a part with only 5 bandaged takes 5.
        var arm = m.Parts[LArm];
        arm.Flesh = 0;
        arm.Bandage = 5;

        Assert.Equal(5f, m.Splint(1, 50, 20, ctx), 3);

        // A vital part is never splinted.
        var vital = Healthy();
        vital.Parts[HeadIx].Flesh = 10;
        vital.Parts[HeadIx].Bandage = 60;

        Assert.False(vital.NeedsSplint(Human, 50));
        Assert.Equal(0f, vital.Splint(1, 50, 20, ctx));
    }

    // ------------------------------------------------------------------ in the world

    internal static GameDatabase KitDatabase()
    {
        FcsRecord Kit(string id, string name, int function, float quality, float charges)
        {
            var r = new FcsRecord { StringId = id, Flags = 0x10, Name = name, RecordType = FcsRecordType.Item };
            r.Ints["item function"] = function;
            r.Floats["quality"] = quality;
            r.Floats["charges"] = charges;
            r.Floats["weight kg"] = 2;
            return r;
        }
        var file = new FcsFile();
        file.Records.AddRange([Kit("72-t", "Test kit", 1, KitQuality, KitCharges), Kit("73-t", "Test robot kit", 12, 50, 500),
                Kit("74-t", "Test splint kit", 2, SplintQuality, 100)]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        return db;
    }

    /// <summary>
    /// A small world of hand-made characters on open ground, with the movement, first aid and body systems (and combat when asked).
    /// </summary>
    sealed class Rig : IDisposable
    {
        public SimWorld World { get; }
        public ItemFactory Items { get; }
        readonly OpenGroundWalkability _walk = new(SyntheticTown.Ground);
        public List<CharacterId> Ids { get; } = [];

        public Rig(int threads = 1, int minPartition = 16, FirstAidSettings? settings = null, ulong seed = 5, bool ai = false)
        {
            Items = new ItemFactory(KitDatabase(), BaseGame);
            var movement = new MovementSystem(new PathService(_walk, true));
            var systems = new List<ITickSystem> { new PlayerSystem(), movement, new FirstAidSystem(BaseGame, BodyOptions.Default, Items, settings),
                    new BodySystem(BaseGame, BodyOptions.Default) };

            // An NPC treats only by a goal, which a mind the AI runs chooses.
            var data = new PopulationData { Db = new GameDatabase(), Sites = [], Factions = [], Relations = FactionRelations.Build([]) };
            if (ai) systems.Insert(1, new AiSystem(data));
            World = new SimWorld(new WorldSettings { Seed = seed, Threads = threads, PublishSnapshots = false, MinPartitionSize = minPartition },
                    _walk, systems);
        }

        /// <summary>
        /// Adds a character at a spot; <paramref name="kits"/> are record ids put in its inventory. All join squad <paramref name="squad"/> (created
        /// when new).
        /// </summary>
        public CharacterId Add(float x, float z, bool player = true, int squad = 0, float medic = 50, params string[] kits)
        {
            var inventory = new Inventory();
            foreach (var k in kits) inventory.Add(Items.Create(k)!);
            var stats = new CharacterStats();
            stats[StatsEnumerated.Medic] = medic;
            stats[StatsEnumerated.Strength] = 50;
            var cold = new CharacterCold
            {
                Name = "C" + Ids.Count, Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50), Inventory = inventory,
                        IsPlayer = player,
                SquadId = squad,
            };
            var hot = new CharacterHot { Position = new Vector3(x, 300, z), MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle };
            var id = World.Characters.Spawn(hot, cold, 0);
            Ids.Add(id);
            var sq = World.Squads.Find(squad);
            if (sq is null) World.Squads.Add(sq = new Squad { Id = squad, TemplateId = "t" });
            sq.Members.Add(id);
            if (player) World.Player.Selection.Add(id);
            return id;
        }

        public CharacterCold Cold(CharacterId id) => World.Characters.Cold(id.Slot)!;
        public MedicalState Body(CharacterId id) => Cold(id).Medical!;
        public CharacterTask Task(CharacterId id) => (CharacterTask)World.Characters.Previous[id.Slot].Task;
        public Vector3 Where(CharacterId id) => World.Characters.Previous[id.Slot].Position;
        public void Say(SimCommand c) => World.Commands.Enqueue(c);
        public ItemInstance Kit(CharacterId id) => Cold(id).Inventory!.All().First(i => i.ItemFunction is 1 or 12);

        /// <summary>
        /// Wounds a part so first aid has something to do: its flesh is set to <paramref name="fraction"/> of the maximum.
        /// </summary>
        public void Hurt(CharacterId id, int part, float fraction) => Body(id).Parts[part].Flesh = Body(id).Parts[part].MaxHp * fraction;

        public void Dispose() => World.Dispose();
    }

    static float Bandage(MedicalState m) => m.Parts.Sum(p => p.Bandage);

    [Fact]
    public void A_medic_walks_to_the_patient_and_bandages_it_with_the_kit_at_the_documented_rate()
    {
        using var rig = new Rig(settings: new FirstAidSettings { AutoNpcs = false });
        var medic = rig.Add(1000, 2000, medic: 50, kits: "72-t");
        var patient = rig.Add(1130, 2000, squad: 1);
        rig.Hurt(patient, RLeg, 0.3f);                 // 70 to bandage
        rig.Hurt(patient, LArm, 0.6f);                 // 40
        rig.World.RunTicks(2);
        float startX = rig.Where(medic).X;
        rig.Say(new TreatOrder([medic], patient) { Tick = rig.World.Tick });

        // The medic walks (the task is Treat), the patient is untouched until it arrives.
        rig.World.RunTicks(10);

        Assert.Equal(CharacterTask.Treat, rig.Task(medic));
        Assert.Equal(0, Bandage(rig.Body(patient)));

        long arrived = -1;
        float before = 0;
        for (int t = 0; t < 1500 && arrived < 0; t++)
        {
            before = Bandage(rig.Body(patient));
            rig.World.RunTick();
            if (Bandage(rig.Body(patient)) > 0) arrived = rig.World.Tick;
        }

        Assert.True(arrived > 0, "the medic reached the patient");
        Assert.True(rig.Where(medic).X > startX + 50);

        // One tick of treatment: skill 50 (injury multiplier 1), kit quality 40: lerp(1, 15, 0.4) x 3 per second, a tick is 1/30 s.
        float expected = MedicalState.TreatmentRate(BaseGame, 50, KitQuality, false) / 30;

        Assert.Equal(expected, Bandage(rig.Body(patient)) - before, 1e-3);   // only the first wounded part in part order takes the rate

        var kit = rig.Kit(medic);
        float charges = kit.Charges;
        float medicBefore = rig.Cold(medic).Stats![StatsEnumerated.Medic];

        // Runs on until nothing is left to bandage.
        for (int t = 0; t < 3000 && rig.Task(medic) == CharacterTask.Treat; t++) rig.World.RunTick();

        Assert.Equal(CharacterTask.Idle, rig.Task(medic));
        Assert.False(rig.Body(patient).NeedsAid(Human, false));

        foreach (var p in rig.Body(patient).Parts) Assert.True(p.Flesh + p.Bandage >= p.MaxHp - 0.01f,
                $"{p.Template.Name} is bandaged up to its maximum");

        Assert.True(kit.Charges < charges && kit.Charges > 0, "the kit was used, not used up");
        Assert.True(rig.Cold(medic).Stats![StatsEnumerated.Medic] > medicBefore, "treating trains the medic skill");
    }

    /// <summary>
    /// docs/modding.md "Job checks": <see cref="DecisionSystem.JobCheck"/> answers as the job pass would, so a Medic job (58) has work while a squad
    /// mate needs bandaging and the medic holds a kit, and none once the kit is gone or nobody is hurt; asking it starts nothing.
    /// </summary>
    [Fact]
    public void A_job_check_tells_whether_a_medic_job_has_a_patient_without_starting_it()
    {
        using var rig = new Rig(settings: new FirstAidSettings { AutoNpcs = false });
        var medic = rig.Add(1000, 2000, medic: 50, kits: "72-t");
        var patient = rig.Add(1060, 2000);
        rig.Cold(medic).Jobs.Add(new Meitou.Simulation.Production.PermaJob(TaskType.JobMedic, null, default));
        rig.World.RunTicks(2);
        var decisions = rig.World.Decisions;

        Assert.False(decisions.JobCheck(rig.World, medic.Slot, 0).Can);   // nobody hurt

        rig.Hurt(patient, RLeg, 0.3f);
        var check = decisions.JobCheck(rig.World, medic.Slot, 0);

        Assert.True(check.Can);
        Assert.False(check.Running);
        Assert.Equal(CharacterTask.Idle, rig.Task(medic));   // a read: nothing started
        Assert.False(decisions.JobCheck(rig.World, medic.Slot, 1).Can);   // no such job

        rig.Cold(medic).Inventory!.Remove(rig.Kit(medic));

        Assert.False(decisions.JobCheck(rig.World, medic.Slot, 0).Can);   // no kit, no work
    }

    /// <summary>
    /// docs/game/ai-tasks.md "Stand still": row 25 lists 42 targetStandingStill before isAtLocation, so a medic whose patient walks asks it for 62
    /// Standing still from afar (row 64), not only once in reach; a patient keeping still far off is not asked.
    /// </summary>
    [Fact]
    public void A_medic_asks_a_walking_patient_to_stand_still_before_it_reaches_it()
    {
        using var rig = new Rig(settings: new FirstAidSettings { AutoNpcs = false });
        var medic = rig.Add(1000, 2000, medic: 50, kits: "72-t");
        var patient = rig.Add(1600, 2000, squad: 1);
        rig.Hurt(patient, RLeg, 0.3f);
        rig.World.RunTicks(2);
        rig.Say(new TreatOrder([medic], patient) { Tick = rig.World.Tick });
        rig.World.RunTicks(10);

        Assert.Equal(CharacterTask.Treat, rig.Task(medic));
        Assert.False(AskedToStandStill(rig, patient), "a patient keeping still is not asked before the medic is in reach");

        rig.Say(new MoveOrder([patient], new Vector3(2600, 0, 2000)) { Tick = rig.World.Tick });
        rig.World.RunTicks(30);

        Assert.True(rig.Where(patient).X - rig.Where(medic).X > 200, "the medic is still far off");
        Assert.True(AskedToStandStill(rig, patient), "the walking patient is asked to stand still from afar");
    }

    /// <summary>
    /// docs/game/ai-tasks.md "Medic jobs", Reach: the treatment's arrival on a character counts from the patient's radius (7 x 3 beyond it while
    /// walking), so a big animal whose body holds the medic off past the flat 14 is still treated.
    /// </summary>
    [Fact]
    public void A_medic_treats_a_big_patient_from_the_edge_of_its_body()
    {
        using var rig = new Rig(settings: new FirstAidSettings { AutoNpcs = false });
        var medic = rig.Add(1000, 2000, medic: 50, kits: "72-t");
        var patient = rig.Add(1030, 2000, squad: 1);
        rig.Cold(patient).Race = new RaceData
        {
            StringId = "17-big", Name = "Big beast", StatMultipliers = Human.StatMultipliers, Anatomy = Human.Anatomy, PathfindFootprintRadius = 20,
        };
        rig.Hurt(patient, RLeg, 0.3f);
        rig.World.RunTicks(2);
        float startX = rig.Where(medic).X;
        rig.Say(new TreatOrder([medic], patient) { Tick = rig.World.Tick });
        rig.World.RunTicks(10);

        Assert.Equal(CharacterTask.Treat, rig.Task(medic));
        Assert.True(Bandage(rig.Body(patient)) > 0, "30 from the centre is within the radius 20 + 21");
        Assert.True(rig.Where(medic).X < startX + 5, "the medic treats from where it stands, not from the centre's 14");
    }

    /// <summary>
    /// Whether the patient's squad blackboard holds a live 62 Standing still request for it.
    /// </summary>
    static bool AskedToStandStill(Rig rig, CharacterId patient)
    {
        var goals = new List<AiGoal>();
        rig.World.Squads.Find(rig.Cold(patient).SquadId)?.Requests?.For(TaskPriority.Urgent, patient, rig.World.Tick, goals);
        return goals.Exists(g => g.Task.Type == TaskType.StandStill);
    }

    [Fact]
    public void A_splint_order_rigs_the_broken_leg_with_the_kit_and_a_medic_without_one_refuses()
    {
        using var rig = new Rig(settings: new FirstAidSettings { AutoNpcs = false });
        var medic = rig.Add(1000, 2000, medic: 50, kits: "74-t");
        var bare = rig.Add(1000, 2200, medic: 50);           // no splint kit of its own
        var patient = rig.Add(1060, 2000, squad: 1);
        var leg = rig.Body(patient).Parts[RLeg];
        leg.Flesh = -10;
        leg.Bandage = 60;
        rig.World.RunTicks(2);

        Assert.True(leg.IsDown);

        rig.Say(new SplintOrder([bare], patient) { Tick = rig.World.Tick });
        rig.World.RunTicks(2);

        Assert.Equal(CharacterTask.Idle, rig.Task(bare));   // "I don't have a splint kit."

        var kit = rig.Cold(medic).Inventory!.All().First(i => i.ItemFunction == 2);
        float charges = kit.Charges;
        rig.Say(new SplintOrder([medic], patient) { Tick = rig.World.Tick });
        rig.World.RunTicks(2);

        Assert.Equal(CharacterTask.Treat, rig.Task(medic));

        for (int t = 0; t < 3000 && rig.Task(medic) == CharacterTask.Treat; t++) rig.World.RunTick();

        Assert.Equal(CharacterTask.Idle, rig.Task(medic));
        Assert.Equal(SplintQuality, leg.Rig, 2);              // up to the cap, 20 for quality 20 (see the formula test)
        Assert.False(leg.IsDown, $"h {leg.Flesh} s {leg.Stun} rig {leg.Rig}");
        Assert.True(kit.Charges < charges, "the kit drained");
    }

    // ------------------------------------------------------------------ determinism

    /// <summary>
    /// The scripted scenario of treating, resting and the medic job, pinned in <see cref="GoldenHashTests"/>.
    /// </summary>
    internal static List<ulong> Scripted(int threads)
    {
        using var rig = new Rig(threads, minPartition: 1, seed: 12, ai: true);
        var a = rig.Add(1000, 2000, player: true, medic: 60, kits: "72-t");
        var b = rig.Add(1060, 2000, player: true);
        var c = rig.Add(1100, 2060, player: true);
        var d = rig.Add(1500, 2000, player: false, squad: 1, medic: 30, kits: "72-t");
        var e = rig.Add(1530, 2000, player: false, squad: 1);
        var f = rig.Add(1560, 2030, player: false, squad: 1);
        rig.Hurt(b, RLeg, 0.3f);
        rig.Hurt(c, LArm, 0.5f);
        rig.Hurt(e, RArm, 0.1f);
        rig.Hurt(f, RLeg, 0.6f);
        Package(rig.World, 1, [Goal(TaskType.JobMedic, TaskPriority.Urgent)]);   // the NPCs treat by their Medic goal (58)
        void Say(SimCommand cmd) => rig.Say(cmd);
        Say(new TreatOrder([a], b) { Tick = 5 });
        Say(new RestOrder([c]) { Tick = 8 });
        Say(new MedicJobCommand([a]) { Tick = 200 });
        Say(new MoveOrder([c], new Vector3(1300, 0, 2200)) { Tick = 260 });
        Say(new TreatOrder([a], a) { Tick = 400 });
        var hashes = new List<ulong>();
        int ran = 0;
        foreach (int target in new[] { 4, 60, 150, 400, 900, 1500 })
        {
            rig.World.RunTicks(target - ran);
            ran = target;
            hashes.Add(rig.World.StateHash());
        }
        var done = (Players: Bandage(rig.Body(b)) + Bandage(rig.Body(c)) + Bandage(rig.Body(a)), Npcs: Bandage(rig.Body(e)) + Bandage(rig.Body(f)));

        Assert.True(done.Players > 100 && done.Npcs > 100, $"the script treats: {done}");

        return hashes;
    }

    /// <summary>
    /// docs/game/ai-tasks.md "Medic jobs" (second pass) and character-stats.md "First aid update" (kitless): a guard with no kit walks to its town's
    /// caged prisoner and bandages it at 1 HP a second.
    /// </summary>
    [Fact]
    public void An_npc_guard_without_a_kit_treats_a_hurt_prisoner_in_its_factions_cage()
    {
        var data = ArrestTests.Town();
        int city = data.FactionIndex("50-a"), stranger = data.FactionIndex("204-gamedata.base");
        var walk = new OpenGroundWalkability((_, _) => 150);
        var items = new ItemFactory(KitDatabase(), BaseGame);
        var systems = new List<ITickSystem>
        {
            new AiSystem(data), new PlayerSystem(), new MovementSystem(new PathService(walk, true)),
                    new FirstAidSystem(BaseGame, BodyOptions.Default, items) { Relations = data.Relations },
            new BodySystem(BaseGame, BodyOptions.Default),
        };
        using var world = new SimWorld(new WorldSettings { Seed = 7, PublishSnapshots = false, MinPartitionSize = 1 }, walk, systems);
        world.Fixtures.RegisterSite(world, data, 0);
        var cage = world.Fixtures.Find("0.0:cageA")!;

        Assert.Equal(city, cage.Owner);

        CharacterId Spawn(Vector3 at, int faction, int squad)
        {
            var stats = new CharacterStats();
            stats[StatsEnumerated.Medic] = 50;
            stats[StatsEnumerated.Strength] = 50;
            var cold = new CharacterCold { Name = "C" + squad, Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50),
                    Inventory = new Inventory(), Faction = faction, SquadId = squad };
            var id = world.Characters.Spawn(new CharacterHot { Position = at, MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle }, cold,
                    0);
            world.Squads.Add(new Squad { Id = squad, TemplateId = "t", Faction = faction, Members = { id } });
            return id;
        }
        var guard = Spawn(cage.Position + new Vector3(0, 0, 300), city, 1);
        var prisoner = Spawn(cage.Position, stranger, 2);

        Assert.True(world.Fixtures.Imprison(world, prisoner, cage));

        GiveGoals(world, 1, [Goal(TaskType.JobMedic, TaskPriority.Urgent)]);   // an NPC treats by its Medic goal (58)
        var body = world.Characters.Cold(prisoner.Slot)!.Medical!;
        body.Parts[RLeg].Flesh = body.Parts[RLeg].MaxHp * 0.4f;   // 60% to bandage
        long started = -1;
        for (int t = 0; t < 600 && started < 0; t++)
        {
            world.RunTick();
            if (Bandage(body) > 0) started = world.Tick;
        }

        Assert.True(started > 0, "the guard reached the prisoner and began");
        Assert.Equal(CharacterTask.Treat, (CharacterTask)world.Characters.Previous[guard.Slot].Task);

        // Without a kit: 1 HP a game second, 1/30 s a tick.
        float before = Bandage(body);
        world.RunTicks(30);

        Assert.Equal(1f, Bandage(body) - before, 0.05);

        for (int t = 0; t < 3000 && (CharacterTask)world.Characters.Previous[guard.Slot].Task == CharacterTask.Treat; t++) world.RunTick();

        Assert.Equal(CharacterTask.Idle, (CharacterTask)world.Characters.Previous[guard.Slot].Task);
        Assert.False(body.NeedsAid(Human, false));
        Assert.True(body.Parts[RLeg].Flesh + body.Parts[RLeg].Bandage >= body.Parts[RLeg].MaxHp - 0.01f, "the leg is bandaged up to its maximum");
        Assert.True(world.Characters.Cold(prisoner.Slot)!.IsImprisoned, "the prisoner stays in its cage");
    }

    /// <summary>
    /// docs/game/character-stats.md "First aid update" (kitless): once a prisoner hurt in several parts is bandaged up, the guard without a kit
    /// stops, though healing goes on turning bandage into flesh (the parts of a Rebirth Slave Shop prisoner seen treated for ever).
    /// </summary>
    [Fact]
    public void A_guard_without_a_kit_stops_once_a_prisoner_hurt_in_several_parts_is_bandaged_up()
    {
        var data = ArrestTests.Town();
        int city = data.FactionIndex("50-a"), stranger = data.FactionIndex("204-gamedata.base");
        var walk = new OpenGroundWalkability((_, _) => 150);
        var items = new ItemFactory(KitDatabase(), BaseGame);
        var systems = new List<ITickSystem>
        {
            new AiSystem(data), new PlayerSystem(), new MovementSystem(new PathService(walk, true)),
                    new FirstAidSystem(BaseGame, BodyOptions.Default, items) { Relations = data.Relations },
            new BodySystem(BaseGame, BodyOptions.Default),
        };
        using var world = new SimWorld(new WorldSettings { Seed = 7, PublishSnapshots = false, MinPartitionSize = 1 }, walk, systems);
        world.Fixtures.RegisterSite(world, data, 0);
        var cage = world.Fixtures.Find("0.0:cageA")!;
        CharacterId Spawn(Vector3 at, int faction, int squad)
        {
            var stats = new CharacterStats();
            stats[StatsEnumerated.Medic] = 50;
            stats[StatsEnumerated.Strength] = 50;
            var cold = new CharacterCold { Name = "C" + squad, Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50),
                    Inventory = new Inventory(), Faction = faction, SquadId = squad };
            var id = world.Characters.Spawn(new CharacterHot { Position = at, MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle }, cold,
                    0);
            world.Squads.Add(new Squad { Id = squad, TemplateId = "t", Faction = faction, Members = { id } });
            return id;
        }
        var guard = Spawn(cage.Position + new Vector3(0, 0, 300), city, 1);
        var prisoner = Spawn(cage.Position, stranger, 2);

        Assert.True(world.Fixtures.Imprison(world, prisoner, cage));

        GiveGoals(world, 1, [Goal(TaskType.JobMedic, TaskPriority.Urgent)]);   // an NPC treats by its Medic goal (58)
        var body = world.Characters.Cold(prisoner.Slot)!.Medical!;

        // The Rebirth prisoner's three hurt parts (41.3, 70.8 and 70.5 of 100).
        foreach (var (part, fraction) in new[] { (HeadIx, 0.413f), (LArm, 0.708f),
                (RLeg, 0.705f) }) body.Parts[part].Flesh = body.Parts[part].MaxHp * fraction;
        CharacterTask Task() => (CharacterTask)world.Characters.Previous[guard.Slot].Task;
        long full = -1;
        for (int t = 0; t < 12000 && (full < 0 || world.Tick < full + 300); t++)
        {
            world.RunTick();
            if (full < 0 && body.Parts.Sum(p => p.Bandage) > 0 && !body.NeedsAid(Human, false)) full = world.Tick;
            if (full >= 0 && Task() != CharacterTask.Treat) break;
        }

        Assert.True(full > 0, "the guard bandaged the prisoner up");
        Assert.NotEqual(CharacterTask.Treat, Task());
    }

    sealed record CagedWorld(SimWorld World, CharacterId Guard, CharacterId Prisoner, MedicalState Body, Vector3 Door) : IDisposable
    {
        public void Dispose() => World.Dispose();
    }

    /// <summary>
    /// A city guard 300 from a cage holding a stranger hurt in the right leg; the cage has a use node 30 to its side (local +X), raised by
    /// <paramref name="rise"/>. With <paramref name="goals"/> the AI runs the guard's squad by them (all its roles), else the guard is an NPC the AI
    /// does not run.
    /// </summary>
    static CagedWorld CagedPrisoner(float rise, AiGoal[]? goals = null)
    {
        // The cage record with a use node 30 to its side (local +X), raised by `rise`.
        var node = SyntheticTown.Rec("56-a", FcsRecordType.Building, "Use node");
        node.Bools["is node"] = true;
        node.Ints["node type"] = 4;
        var data = ArrestTests.Town([node]);
        var withDoor = SyntheticTown.Rec("54-a", FcsRecordType.Building, "Prisoner Cage");   // a later file adds the node to the cage, as a mod would
        withDoor.Instances.Add(new FcsInstance { Id = "door", Target = "56-a", Position = new Vector3(30, rise, 0) });
        var edit = new FcsFile();
        edit.Records.Add(withDoor);
        data.Db.Apply(edit, "door.mod");
        int city = data.FactionIndex("50-a"), stranger = data.FactionIndex("204-gamedata.base");
        var walk = new OpenGroundWalkability((_, _) => 150);
        var items = new ItemFactory(KitDatabase(), BaseGame);
        ITickSystem[] systems =
        [
            .. goals is null ? Array.Empty<ITickSystem>() : [new AiSystem(data)],
            new PlayerSystem(), new MovementSystem(new PathService(walk, true)),
                    new FirstAidSystem(BaseGame, BodyOptions.Default, items) { Relations = data.Relations },
            new BodySystem(BaseGame, BodyOptions.Default),
        ];
        var world = new SimWorld(new WorldSettings { Seed = 7, PublishSnapshots = false, MinPartitionSize = 1 }, walk, systems);
        world.Fixtures.RegisterSite(world, data, 0);
        var cage = world.Fixtures.Find("0.0:cageA")!;
        var door = FixtureRegistry.ExitSpot(cage)!.Value;
        CharacterId Spawn(Vector3 at, int faction, int squad)
        {
            var stats = new CharacterStats();
            stats[StatsEnumerated.Medic] = 50;
            stats[StatsEnumerated.Strength] = 50;
            var cold = new CharacterCold { Name = "C" + squad, Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50),
                    Inventory = new Inventory(), Faction = faction, SquadId = squad };
            var id = world.Characters.Spawn(new CharacterHot { Position = at, MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle }, cold,
                    0);
            world.Squads.Add(new Squad { Id = squad, TemplateId = "t", Faction = faction, Members = { id } });
            return id;
        }
        var guard = Spawn(cage.Position + new Vector3(0, 0, -300), city, 1);
        var prisoner = Spawn(cage.Position, stranger, 2);

        Assert.True(world.Fixtures.Imprison(world, prisoner, cage));

        var body = world.Characters.Cold(prisoner.Slot)!.Medical!;
        body.Parts[RLeg].Flesh = body.Parts[RLeg].MaxHp * 0.4f;
        if (goals is not null) GiveGoals(world, 1, goals);
        return new CagedWorld(world, guard, prisoner, body, door);
    }

    /// <summary>
    /// Gives a squad one AI package with <paramref name="goals"/> in every role, and the AI's first serial step its minds.
    /// </summary>
    static void GiveGoals(SimWorld world, int squad, AiGoal[] goals)
    {
        Package(world, squad, goals);
        world.RunTick();
    }

    /// <summary>
    /// Gives a squad one AI package with <paramref name="goals"/> in every role; the AI's next serial step makes its minds.
    /// </summary>
    static void Package(SimWorld world, int squad, AiGoal[] goals)
    {
        var board = new Blackboard([new(0, new AiPackage { Id = "p", Name = "p", Roles = [goals, goals, goals, [], []] })]);
        board.Update();
        world.Squads.Find(squad)!.Ai = board;
    }

    static AiGoal Goal(TaskType type, TaskPriority priority) =>
        new(new AiTask("t", type.ToString(), type, priority, TaskTargetType.Specific, TaskEndEvent.Nothing), 0, 100, 1);

    /// <summary>
    /// docs/game/ai-tasks.md "Medic jobs": an NPC the AI runs treats as its Medic goal (58, Urgent in the guard packages), scored at the patient
    /// finder's kept score, so a guard holding its post leaves it for a caged prisoner; one whose lists hold no 58 never treats. Catches the old
    /// rule, under which only an idle NPC looked for a patient (issue #163).
    /// </summary>
    [Theory]
    [InlineData(true)]
    public void A_guard_on_its_post_treats_a_caged_prisoner_by_its_medic_goal(bool listsMedic)
    {
        var post = Goal(TaskType.HoldPosition, TaskPriority.NonUrgent);
        AiGoal[] goals = listsMedic ? [post, Goal(TaskType.JobMedic, TaskPriority.Urgent)] : [post];
        using var c = CagedPrisoner(0, goals);

        Assert.NotNull(c.World.Characters.Cold(c.Guard.Slot)!.Ai);

        for (int t = 0; t < 3000 && Bandage(c.Body) == 0; t++) c.World.RunTick();

        Assert.Equal(listsMedic, Bandage(c.Body) > 0);
    }

    sealed class BoxSight(TownBuilding building, float halfExtent) : ISightSource
    {
        public InteriorVolume? Room(TownBuilding b)
        {
            if (b.Key != building.Key) return null;
            var p = b.Position;
            Vector2[] box =
            [
                new(p.X - halfExtent, p.Z - halfExtent),
                new(p.X + halfExtent, p.Z - halfExtent),
                new(p.X + halfExtent, p.Z + halfExtent),
                new(p.X - halfExtent, p.Z + halfExtent),
            ];
            return new InteriorVolume(b.Key, box, p.Y - 50, p.Y + 200);
        }

        public IReadOnlyList<WorldLight> Lights(TownBuilding b) => [];
    }

    static (SimWorld World, CharacterId[] Guards, CharacterId Prisoner) HomeBuildingCagedEnemy(int guardCount)
    {
        var data = ArrestTests.Town();
        int city = data.FactionIndex("50-a"), enemy = data.FactionIndex("204-gamedata.base");
        data.Relations.Set(city, enemy, -100);
        data.Relations.Set(enemy, city, -100);
        var walk = new OpenGroundWalkability((_, _) => 150);
        var items = new ItemFactory(KitDatabase(), BaseGame);
        ITickSystem[] systems =
        [
            new AiSystem(data), new PlayerSystem(), new MovementSystem(new PathService(walk, true)),
            new FirstAidSystem(BaseGame, BodyOptions.Default, items) { Relations = data.Relations },
            new BodySystem(BaseGame, BodyOptions.Default),
        ];
        var world = new SimWorld(new WorldSettings { Seed = 7, PublishSnapshots = false, MinPartitionSize = 1 }, walk, systems);
        world.Fixtures.RegisterSite(world, data, 0);
        var cage = world.Fixtures.Find("0.0:cageA")!;
        var home = data.Sites[0].Buildings.First(b => b.Key == cage.Building);
        world.Sight.Add(new BoxSight(home, 400), home);

        CharacterId Spawn(Vector3 at, int faction, int squad, string name)
        {
            var stats = new CharacterStats();
            stats[StatsEnumerated.Medic] = 50;
            stats[StatsEnumerated.Strength] = 50;
            var cold = new CharacterCold { Name = name, Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50),
                    Inventory = new Inventory(), Faction = faction, SquadId = squad };
            var hot = new CharacterHot { Position = at, MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle };
            var id = world.Characters.Spawn(hot, cold, 0);
            if (world.Squads.Find(squad) is { } existing)
                existing.Members.Add(id);
            else
                world.Squads.Add(new Squad { Id = squad, TemplateId = "t", Faction = faction, HomeBuilding = home, Members = { id } });
            return id;
        }

        var guards = new CharacterId[guardCount];
        for (int g = 0; g < guardCount; g++)
            guards[g] = Spawn(cage.Position + new Vector3(g * 20, 0, 150), city, 1, "Guard" + g);
        var prisoner = Spawn(cage.Position, enemy, 2, "EnemyPrisoner");

        Assert.True(world.Fixtures.Imprison(world, prisoner, cage));
        var body = world.Characters.Cold(prisoner.Slot)!.Medical!;
        body.Parts[RLeg].Flesh = body.Parts[RLeg].MaxHp * 0.4f;
        GiveGoals(world, 1, [Goal(TaskType.JobMedic, TaskPriority.Urgent)]);
        world.Sight.Update(world);
        return (world, guards, prisoner);
    }

    [Fact]
    public void Caged_prisoners_pass_skips_unreachable_prisoner_marked_path_impossible()
    {
        var (world, guards, prisoner) = HomeBuildingCagedEnemy(1);
        using var _ = world;

        PursuitSystem.GiveUp(world, world.Characters.Cold(guards[0].Slot)!, prisoner);
        for (int t = 0; t < 120; t++)
        {
            world.RunTick();
            Assert.NotEqual(CharacterTask.Treat, (CharacterTask)world.Characters.Previous[guards[0].Slot].Task);
        }
    }

    [Fact]
    public void Caged_prisoners_pass_lets_multiple_guards_treat_one_prisoner()
    {
        var (world, guards, _) = HomeBuildingCagedEnemy(3);
        using var _ = world;

        int maxTreating = 0;
        for (int t = 0; t < 120; t++)
        {
            world.RunTick();
            int treating = guards.Count(g => (CharacterTask)world.Characters.Previous[g.Slot].Task == CharacterTask.Treat);
            if (treating > maxTreating) maxTreating = treating;
        }

        Assert.True(maxTreating > 1);
    }

    /// <summary>
    /// Raiders in the open, the first with a wounded, knocked-out captive on its shoulder, the others with a first aid kit. Their patrol scores 1
    /// (0.25 at weight 4) and the Medic goal weighs 1.7, as the way home and Medic do in the raid packages.
    /// </summary>
    sealed class WayHome : IDisposable
    {
        public SimWorld World { get; }
        public CharacterId[] Raiders { get; }
        public CharacterId Captive { get; }
        public MedicalState Body => World.Characters.Cold(Captive.Slot)!.Medical!;

        /// <summary>
        /// How many of the raiders treat now.
        /// </summary>
        public int Treating => Raiders.Count(r => (CharacterTask)World.Characters.Previous[r.Slot].Task == CharacterTask.Treat);

        /// <summary>
        /// The raiders stand <paramref name="gap"/> apart. With <paramref name="deaf"/> the carrier is alone in a squad without goals, so it does not
        /// stop for a medic.
        /// </summary>
        public WayHome(int raiders, float gap, bool deaf = false)
        {
            var data = ArrestTests.Town();
            int city = data.FactionIndex("50-a");
            var walk = new OpenGroundWalkability((_, _) => 150);
            var items = new ItemFactory(KitDatabase(), BaseGame);
            World = new SimWorld(new WorldSettings { Seed = 7, PublishSnapshots = false, MinPartitionSize = 1 }, walk,
            [
                new AiSystem(data), new PlayerSystem(), new MovementSystem(new PathService(walk, true)),
                new CarrySystem(BaseGame, BodyOptions.Default, 1) { Relations = data.Relations },
                new FirstAidSystem(BaseGame, BodyOptions.Default, items) { Relations = data.Relations }, new BodySystem(BaseGame, BodyOptions.Default),
            ]);
            Raiders = [Spawn(0, city, deaf ? 3 : 1, null),
                    .. Enumerable.Range(1, raiders - 1).Select(k => Spawn(gap * k, city, 1, items.Create("72-t")))];
            Captive = Spawn(0, data.FactionIndex("204-gamedata.base"), 2, null);

            Body.Parts[RLeg].Flesh = Body.Parts[RLeg].MaxHp * 0.6f;
            Body.KnockOut(100_000);
            World.Characters.Cold(Captive.Slot)!.CarriedBy = Raiders[0];
            World.Characters.Cold(Raiders[0].Slot)!.Carrying = Captive;

            static AiGoal Weighed(TaskType type, float weight) =>
                new(new AiTask("t", type.ToString(), type, TaskPriority.NonUrgent, TaskTargetType.Specific, TaskEndEvent.Nothing), 0, 100, weight);
            Package(World, 1, [Weighed(TaskType.Patrol, 4), Weighed(TaskType.JobMedic, 1.7f)]);
        }

        CharacterId Spawn(float behind, int faction, int squad, ItemInstance? kit)
        {
            var stats = new CharacterStats();
            stats[StatsEnumerated.Medic] = 50;
            stats[StatsEnumerated.Strength] = 50;
            var cold = new CharacterCold { Name = "C" + squad, Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50),
                    Inventory = new Inventory(), Faction = faction, SquadId = squad };
            if (kit is not null) cold.Inventory.Add(kit);
            var id = World.Characters.Spawn(new CharacterHot { Position = new Vector3(2000, 150, 9000 - behind), MaxSpeed = 77, WalkSpeed = 15,
                    Task = (byte)CharacterTask.Idle }, cold, 0);
            if (World.Squads.Find(squad) is not { } members)
                World.Squads.Add(members = new Squad { Id = squad, TemplateId = "t", Faction = faction, Leader = id });
            members.Members.Add(id);
            return id;
        }

        public void Dispose() => World.Dispose();
    }

    /// <summary>
    /// docs/game/ai-tasks.md "Medic jobs" (#4238): the Medic goal scores its desire while there is a patient, however small the need, so raiders with
    /// free hands leave their way for a captive on a squad mate's shoulder; the crowd factor keeps the others on it. Catches the need lowering the
    /// goal's score (nobody treats) and a crowd counted only on the package cadence (the whole squad starts together).
    /// </summary>
    [Fact]
    public void A_few_raiders_bandage_the_captive_on_a_squad_mates_shoulder()
    {
        using var home = new WayHome(raiders: 7, gap: 20);
        int most = 0;
        for (int t = 0; t < 900 && home.Body.NeedsAid(Human, false); t++)
        {
            home.World.RunTick();
            most = Math.Max(most, home.Treating);
        }

        Assert.False(home.Body.NeedsAid(Human, false), "the captive is bandaged up");
        Assert.Equal(home.Raiders[0], home.World.Characters.Cold(home.Captive.Slot)!.CarriedBy);
        Assert.InRange(most, 1, 3);
    }

    /// <summary>
    /// A medic running at 70 comes close to a carrier walking off at 55 that does not stop for it (docs/game/ai-tasks.md "Medic jobs", #4238).
    /// Catches a walk aimed at where the patient was: the medic then stays further behind for good.
    /// </summary>
    [Fact]
    public void A_medic_catches_up_with_the_carrier_of_its_patient()
    {
        using var home = new WayHome(raiders: 2, gap: 100, deaf: true);
        home.World.Commands.Enqueue(new MoveOrder([home.Raiders[0]], new Vector3(2000, 0, 20_000)) { Tick = 0 });
        var places = home.World.Characters;
        float nearest = float.MaxValue;
        for (int t = 0; t < 900; t++)
        {
            home.World.RunTick();
            nearest = Math.Min(nearest, Vector3.Distance(places.Previous[home.Raiders[1].Slot].Position, places.Previous[home.Captive.Slot].Position));
        }

        Assert.True(places.Previous[home.Raiders[0].Slot].Position.Z > 10_000, "the carrier walks on");
        Assert.InRange(nearest, 0, 25);   // 18 here, 30 on paths to where the patient was
    }

    /// <summary>
    /// #2704: in multiplayer, shift-clicking Medic must inspect the commanding seat's active squad (not seat 0's) so a joined client whose squad
    /// includes a robot receives the Robotics job even when the host's squad has no robot.
    /// </summary>
    [Fact]
    public void Multiplayer_seat_shift_medic_checks_commanding_seats_active_squad_for_robotics()
    {
        using var rig = new Rig(ai: false);
        var hostHuman = rig.Add(1000, 2000, player: true, squad: 0, medic: 50, kits: "72-t");

        // Second player seat (joined multiplayer client) with its own faction and active squad containing a robot.
        var clientFaction = rig.World.Players.AddFaction(5);
        var clientSeat = rig.World.Players.AddSeat(clientFaction);
        var clientSquad = new Squad { Id = 10, TemplateId = "t", Faction = clientFaction.Index };
        rig.World.Squads.Add(clientSquad);
        clientSeat.Squad = clientSquad.Id;

        var robotRace = Human with { IsRobot = true, HungerRate = 0 };
        var clientMedic = rig.Add(1200, 2000, player: false, squad: 10, medic: 50, kits: "72-t");
        rig.Cold(clientMedic).Faction = clientFaction.Index;
        rig.Cold(clientMedic).IsPlayer = true;

        var clientRobot = rig.Add(1220, 2000, player: false, squad: 10, medic: 10);
        rig.Cold(clientRobot).Faction = clientFaction.Index;
        rig.Cold(clientRobot).IsPlayer = true;
        rig.Cold(clientRobot).Race = robotRace;

        rig.Say(new MedicJobCommand([clientMedic], Job: true) { Tick = rig.World.Tick, Seat = 1 });
        rig.World.RunTicks(2);

        var jobs = rig.Cold(clientMedic).Jobs;
        Assert.Contains(jobs, j => j.Type == TaskType.JobMedic);
        Assert.Contains(jobs, j => j.Type == TaskType.JobRepairRobot);
        Assert.Contains(jobs, j => j.Type == TaskType.SplintJob);

        // Host's own human-only squad still receives Medic + Splint without Robotics.
        rig.Say(new MedicJobCommand([hostHuman], Job: true) { Tick = rig.World.Tick, Seat = 0 });
        rig.World.RunTicks(2);
        Assert.DoesNotContain(rig.Cold(hostHuman).Jobs, j => j.Type == TaskType.JobRepairRobot);
    }

    /// <summary>
    /// #2713: robots never eat or desire food (even with low hunger and food in their inventory).
    /// </summary>
    [Fact]
    public void Robots_never_eat_or_want_food()
    {
        var db = KitDatabase();
        var foodRec = new FcsRecord { StringId = "food-1", Flags = 0x10, Name = "Dried Meat", RecordType = FcsRecordType.Item };
        foodRec.Ints["item function"] = FeedSystem.FoodFunction;
        foodRec.Ints["inventory footprint width"] = 1;
        foodRec.Ints["inventory footprint height"] = 1;
        foodRec.Floats["charges"] = 15;
        foodRec.Floats["weight kg"] = 0.2f;
        var foodFile = new FcsFile();
        foodFile.Records.Add(foodRec);
        db.Apply(foodFile, "food.mod");
        var items = new ItemFactory(db, BaseGame);
        var feed = new FeedSystem(items, new FeedSettings { CheckEveryTicks = 1 });
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        using var world = new SimWorld(new WorldSettings { Seed = 5, PublishSnapshots = false, MinPartitionSize = 1 }, walk,
            [new PlayerSystem(), feed, new BodySystem(BaseGame, BodyOptions.Default)]);

        var robotRace = Human with { IsRobot = true, HungerRate = 0 };
        var inv = new Inventory();
        inv.Add(items.Create("food-1")!);
        var med = MedicalState.Create(robotRace, 50);
        med.Hunger = 1.0f;
        var robot = world.Characters.Spawn(new CharacterHot { Position = new Vector3(1000, 0, 2000), Alive = true }, new CharacterCold
        {
            Name = "Zan",
            Faction = world.Player.Faction,
            IsPlayer = true,
            SquadId = 0,
            Race = robotRace,
            Medical = med,
            Inventory = inv,
        }, 0);
        var cold = world.Characters.Cold(robot.Slot)!;

        Assert.Equal(0f, FeedSystem.EatDesire(world, robot.Slot, cold));
        world.RunTicks(5);
        Assert.Single(inv.Items);
        Assert.Equal(15f, inv.Items[0].Charges);
        Assert.Equal(0f, med.Fed);
    }

    /// <summary>
    /// docs/game/ai-tasks.md "Medic jobs" (pass 2): a prisoner whose cage passes only by its faction (no squad of the faction has a home holding
    /// it) is treated by one medic at a time, not by a medic of every squad in sight (engine choice; a camp's guards, 125 of them, treated two caged
    /// slaves at once).
    /// </summary>
    [Fact]
    public void A_prisoner_caged_by_the_faction_alone_is_treated_by_one_squad_not_every_squad()
    {
        var (squads, most) = MedicCrowd(homes: false);

        Assert.Single(squads);
        Assert.Equal(1, most);
    }

    /// <summary>
    /// docs/game/ai-tasks.md "Medic jobs" (pass 5, <b>Verified</b> in the original: a whole squad treats one caged prisoner): squads whose home holds
    /// the cage all treat it, as before.
    /// </summary>
    [Fact]
    public void Squads_whose_home_holds_the_cage_all_treat_its_prisoner()
    {
        var (squads, most) = MedicCrowd(homes: true, cap: false);

        Assert.Equal(4, squads.Count);
        Assert.True(most > 4, $"most treating at once: {most}");
    }

    /// <summary>
    /// docs/optional-fixes.md "A whole squad treats one prisoner": with the fix, no more than two medics treat the prisoner at once, where the four
    /// squads whose home holds its cage all knelt at it.
    /// </summary>
    [Fact]
    public void With_the_fix_at_most_two_medics_treat_one_prisoner()
    {
        var (squads, most) = MedicCrowd(homes: true, cap: true);

        Assert.NotEmpty(squads);
        Assert.InRange(most, 1, FirstAidSystem.MedicsPerPatient);
    }

    /// <summary>
    /// Four squads of three guards of the cage's faction by a wounded unshackled slave in a cage of that faction; with <paramref name="homes"/> every
    /// squad's home is the cage's building, else no squad has a home; <paramref name="cap"/> is
    /// <see cref="SimWorld.MedicsPerPatientFix"/>. Returns the squads that treated it within 10 s and the most treating at once.
    /// </summary>
    static (HashSet<int> Squads, int Most) MedicCrowd(bool homes, bool cap = false)
    {
        var data = ArrestTests.Town();
        int city = data.FactionIndex("50-a"), enemy = data.FactionIndex("204-gamedata.base");
        data.Relations.Set(city, enemy, -100);
        data.Relations.Set(enemy, city, -100);
        var walk = new OpenGroundWalkability((_, _) => 150);
        var items = new ItemFactory(KitDatabase(), BaseGame);
        ITickSystem[] systems =
        [
            new AiSystem(data), new PlayerSystem(), new MovementSystem(new PathService(walk, true)),
            new FirstAidSystem(BaseGame, BodyOptions.Default, items) { Relations = data.Relations },
            new BodySystem(BaseGame, BodyOptions.Default),
        ];
        using var world = new SimWorld(new WorldSettings { Seed = 7, PublishSnapshots = false, MinPartitionSize = 1 }, walk, systems);
        world.MedicsPerPatientFix = cap;
        world.Fixtures.RegisterSite(world, data, 0);
        var cage = world.Fixtures.Find("0.0:cageA")!;
        var home = data.Sites[0].Buildings.First(b => b.Key == cage.Building);
        world.Sight.Add(new BoxSight(home, 400), home);

        CharacterId Spawn(Vector3 at, int faction, int squad)
        {
            var stats = new CharacterStats();
            stats[StatsEnumerated.Medic] = 50;
            stats[StatsEnumerated.Strength] = 50;
            var cold = new CharacterCold { Name = "C" + squad, Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50),
                    Inventory = new Inventory(), Faction = faction, SquadId = squad };
            var hot = new CharacterHot { Position = at, MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle };
            var id = world.Characters.Spawn(hot, cold, 0);
            if (world.Squads.Find(squad) is { } existing)
            {
                existing.Members.Add(id);
            }
            else
            {
                world.Squads.Add(new Squad { Id = squad, TemplateId = "t", Faction = faction, HomeBuilding = homes && faction == city ? home : null,
                        Members = { id } });
            }
            return id;
        }

        var guards = new List<CharacterId>();
        for (int squad = 1; squad <= 4; squad++)
        {
            for (int g = 0; g < 3; g++) guards.Add(Spawn(cage.Position + new Vector3(g * 20 + squad * 70, 0, 150), city, squad));
        }

        var prisoner = Spawn(cage.Position, enemy, 9);
        var slave = world.Characters.Cold(prisoner.Slot)!;

        Assert.True(world.Fixtures.Imprison(world, prisoner, cage));

        FixtureRegistry.Enslave(world, slave, city, 1);
        slave.Medical!.Parts[RLeg].Flesh = slave.Medical.Parts[RLeg].MaxHp * 0.4f;
        for (int squad = 1; squad <= 4; squad++) Package(world, squad, [Goal(TaskType.JobMedic, TaskPriority.Urgent)]);
        world.RunTick();
        world.Sight.Update(world);

        var squads = new HashSet<int>();
        int most = 0;
        for (int t = 0; t < 300; t++)
        {
            world.RunTick();
            int treating = 0;
            foreach (var g in guards)
            {
                var c = world.Characters.Cold(g.Slot)!;
                if ((CharacterTask)world.Characters.Previous[g.Slot].Task != CharacterTask.Treat || c.TreatTarget != prisoner)
                    continue;

                squads.Add(c.SquadId);
                treating++;
            }

            most = Math.Max(most, treating);
        }

        return (squads, most);
    }
}
