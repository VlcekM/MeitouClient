using System.Numerics;
using System.Reflection;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.FirstAid;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using Meitou.Tests.Bodies;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The serial decision look's fast paths (docs/simulation.md "Server scaling", "Serial decision look"), each exactly what a plain scan gives: the
/// registry's seat index, the chair search that walks it, the operator count of a job's machine, and the medic finder's scan for the characters the
/// patient grid cannot place.
/// </summary>
public class ServerDecisionLookTests
{
    #region Shared setup

    /// <summary>
    /// The systems the decision look's tests run: the player's commands, movement and production (whose job sources are the look's), and the
    /// population that starts the player.
    /// </summary>
    const StandardParts DecisionParts = StandardParts.Player | StandardParts.Movement | StandardParts.Production;

    /// <summary>
    /// The functions of a chair and a throne (BF_CHAIR, BF_THRONE), written as numbers so the reference does not use the index's own test.
    /// </summary>
    const int Chair = 17, Throne = 24;

    /// <summary>
    /// The function of a machine that is no seat.
    /// </summary>
    const int Bench = 3;

    /// <summary>
    /// The player's faction on the synthetic town's started world, which owns the chairs.
    /// </summary>
    static int OwnerOf(SimWorld world) => world.Players.Factions[0].Index;

    /// <summary>
    /// Adds a building of record <paramref name="record"/> to the world at <paramref name="at"/>, owned by <paramref name="owner"/>, and returns
    /// its site id.
    /// </summary>
    static string Build(SimWorld world, string record, Vector3 at, int owner, bool complete = true)
    {
        string id = world.Buildings.NewId(WorldLayout.ZoneOf(at.X, at.Z));
        world.Buildings.Add(new BuildSite { Id = id, Record = record, Position = at, Owner = owner, Materials = [], Complete = complete });

        return id;
    }

    /// <summary>
    /// How many living characters are on the operate task at <paramref name="site"/>.
    /// </summary>
    static int OperatorsOn(SimWorld world, string site)
    {
        var table = world.Characters;
        int n = 0;
        for (int i = 0; i < table.HighWater; i++)
        {
            if (table.Next[i].Alive && table.Next[i].Task == (byte)CharacterTask.Operate && table.Cold(i)?.OperateSite == site) n++;
        }

        return n;
    }

    /// <summary>
    /// Adds <paramref name="count"/> bare characters far from everything, so the table holds that many more slots.
    /// </summary>
    static void AddFillers(SimWorld world, int count)
    {
        for (int i = 0; i < count; i++)
        {
            var hot = new CharacterHot { Position = new Vector3(80000, 300, 80000 + i), Task = (byte)CharacterTask.Idle };
            world.Characters.Spawn(hot, new CharacterCold { Name = "filler" }, world.Tick);
        }
    }

    #endregion

    #region The seat index

    /// <summary>
    /// A machine of site <paramref name="site"/> whose building has <paramref name="function"/>.
    /// </summary>
    static Machine MachineOf(string site, int function) =>
        new() { Site = site, Data = new MachineData { Id = "rec-" + site, Name = site, Function = function } };

    /// <summary>
    /// The seats of <paramref name="registry"/> the plain way: every machine whose function is a chair's or a throne's, in the registry's order.
    /// </summary>
    static List<Machine> SeatsByScan(MachineRegistry registry) => [.. registry.All.Where(m => m.Data.Function is Chair or Throne)];

    /// <summary>
    /// <see cref="MachineRegistry.Seats"/> holds the machines a scan of <see cref="MachineRegistry.All"/> finds, in its order, after each kind of
    /// change to the set: an add, a replace that turns a seat into a bench and a bench into a chair (in place), a replace of a site it has not got,
    /// a remove of a seat, a bench and a site it has not got, and a clear. Catches an index that goes stale after any of them.
    /// </summary>
    [Fact]
    public void The_seat_index_equals_a_scan_of_the_machines_after_every_change()
    {
        var registry = new MachineRegistry();
        List<(string Step, Action Change)> steps =
        [
            ("add", () => { registry.Add(MachineOf("c1", Chair)); registry.Add(MachineOf("b1", Bench)); registry.Add(MachineOf("t1", Throne)); }),
            ("add after", () => { registry.Add(MachineOf("c2", Chair)); registry.Add(MachineOf("b2", Bench)); }),
            ("replace a chair by a bench", () => registry.Replace(MachineOf("c1", Bench))),
            ("replace a bench by a chair", () => registry.Replace(MachineOf("b1", Chair))),
            ("replace a throne by a throne", () => registry.Replace(MachineOf("t1", Throne))),
            ("replace a site it has not got", () => registry.Replace(MachineOf("c3", Chair))),
            ("remove a seat", () => registry.Remove("t1")),
            ("remove a bench", () => registry.Remove("b2")),
            ("remove a site it has not got", () => registry.Remove("nowhere")),
            ("add again", () => registry.Add(MachineOf("t2", Throne))),
            ("clear", registry.Clear),
            ("add after clear", () => registry.Add(MachineOf("c9", Chair))),
        ];

        foreach (var (step, change) in steps)
        {
            change();

            string sites = string.Join(", ", registry.Seats.Select(m => m.Site));
            Assert.True(SeatsByScan(registry).SequenceEqual(registry.Seats), $"{step}: the index holds {sites}");
        }
    }

    #endregion

    #region The chair search

    /// <summary>
    /// The records of a chair, a throne and a bench of a function that is no seat, as buildings.
    /// </summary>
    static List<FcsRecord> SeatRecords()
    {
        List<FcsRecord> records = [];
        foreach (var (id, function) in new[] { ("chair", Chair), ("throne", Throne), ("bench", Bench) })
        {
            var functionality = SyntheticTown.Rec(id + "-fn", FcsRecordType.BuildingFunctionality, id + "-fn");
            functionality.Ints["function"] = function;
            var building = SyntheticTown.Rec(id + "-b", FcsRecordType.Building, id);
            building.References["functionality"] = [SyntheticTown.Ref(id + "-fn")];
            records.AddRange([functionality, building]);
        }

        return records;
    }

    /// <summary>
    /// The chair the old search found for the character in <paramref name="slot"/>: a scan of every machine for the nearest seat of the character's
    /// side, complete and within <see cref="ProductionSystem.SeatRange"/>, that fewer than its operators' limit sit on, ties to the lower site id.
    /// </summary>
    static string? ChairByScan(SimWorld world, int slot)
    {
        var table = world.Characters;
        var cold = table.Cold(slot)!;
        var at = table.Next[slot].Position;
        string? best = null;
        float bestGap = float.MaxValue;
        foreach (var m in world.Machines.All)
        {
            if (m.Data.Function is not (Chair or Throne) || world.Buildings.Find(m.Site) is not { Complete: true } site) continue;
            if (!world.Players.SideOwns(cold, site.Owner)) continue;
            if (OperatorsOn(world, m.Site) - (cold.OperateSite == m.Site ? 1 : 0) >= m.Data.MaxOperators) continue;

            float gap = MathF.Sqrt(MathF.Pow(site.Position.X - at.X, 2) + MathF.Pow(site.Position.Z - at.Z, 2));
            bool nearer = gap < bestGap || gap == bestGap && string.CompareOrdinal(m.Site, best) < 0;
            if (gap > ProductionSystem.SeatRange || !nearer) continue;

            (best, bestGap) = (m.Site, gap);
        }

        return best;
    }

    /// <summary>
    /// The sitting search over the registry's seat index picks the seat the full scan of every machine did, character after character as the seats
    /// fill: with seats of another faction, an unfinished one, a bench nearer than most, a chair and a throne at the same distance, one out of range
    /// and none left for the last. Catches an index that misses a seat, orders them differently, or admits one the scan passed over.
    /// </summary>
    [Fact]
    public void The_chair_search_finds_the_seat_the_full_scan_finds_as_the_seats_fill()
    {
        var (world, population, _, _) = ServerTown.Started(null, extra: SeatRecords(), parts: DecisionParts);
        using var _ = world;
        int owner = OwnerOf(world);
        var here = ServerTown.SquadPosition(world, world.Players.Seats[0]);
        var sitters = ChairSitters(world, population, here, 6);
        string[] buildings = ["chair-b", "chair-b", "chair-b", "chair-b", "throne-b", "chair-b", "chair-b", "chair-b", "bench-b"];
        Vector3[] offsets = [new(20, 0, 0), new(40, 0, 0), new(590, 0, 0), new(700, 0, 0), new(-120, 0, 0), new(0, 0, 120), new(0, 0, -300), default,
            new(5, 0, 0)];
        for (int i = 0; i < buildings.Length; i++)
        {
            int ownedBy = i == 0 ? owner + 50 : owner;
            Build(world, buildings[i], here + offsets[i], ownedBy, complete: i != 1);
        }
        world.RunTicks(2);

        Assert.True(world.Machines.Seats.Count < world.Machines.All.Count, "a machine that is no seat must be there for the index to skip");

        var picked = new List<string?>();
        foreach (int slot in sitters)
        {
            string? expected = ChairByScan(world, slot);
            world.Characters.Cold(slot)!.Orders |= CharacterOrders.Jobs;
            world.RunTicks(2 * ProductionSystem.JobCheckTicks + 2);

            picked.Add(world.Characters.Cold(slot)!.OperateSite);
            Assert.Equal(expected, world.Characters.Cold(slot)!.OperateSite);
        }

        // five seats are in reach and free to the player (the zero-distance chair, the tied throne and chair, 300 and 590 away), one sitter too many
        Assert.Equal(5, picked.Count(site => site is not null));
        Assert.Equal(5, picked.Distinct().Count(site => site is not null));
        Assert.Null(picked[^1]);
    }

    /// <summary>
    /// The slots of <paramref name="count"/> player characters standing at <paramref name="at"/> with their jobs off (so each takes up the chair
    /// search in turn), unselected.
    /// </summary>
    static List<int> ChairSitters(SimWorld world, PopulationSystem population, Vector3 at, int count)
    {
        var squad = world.Squads.Find(world.Players.Seats[0].Squad)!;
        while (squad.Members.Count < count)
        {
            var id = population.SpawnIntoPlayerSquad(world, squad.Id, "2-t", new Vector2(at.X, at.Z), new SpawnOptions(IgnoreCaps: true));
            Assert.False(id.IsNone);
        }

        world.Players.Seats[0].Selection.Clear();
        var slots = squad.Members.Take(count).Select(id => id.Slot).ToList();
        foreach (int slot in slots)
        {
            world.Characters.Cold(slot)!.Orders &= ~(CharacterOrders.Jobs | CharacterOrders.Sneak);
            world.Characters.Next[slot].Position = at;
        }

        return slots;
    }

    #endregion

    #region The operator count

    /// <summary>
    /// How many characters the turret of <see cref="TurretRecords"/> takes.
    /// </summary>
    const int TurretOperators = 3;

    /// <summary>
    /// A turret building (function 12) that <see cref="TurretOperators"/> characters man.
    /// </summary>
    static List<FcsRecord> TurretRecords()
    {
        var functionality = SyntheticTown.Rec("turret-fn", FcsRecordType.BuildingFunctionality, "turret-fn");
        functionality.Ints["function"] = ObjectRanges.TurretFunction;
        var building = SyntheticTown.Rec("turret-b", FcsRecordType.Building, "turret");
        building.References["functionality"] = [SyntheticTown.Ref("turret-fn")];
        building.Ints["max operators"] = TurretOperators;

        return [functionality, building];
    }

    /// <summary>
    /// A player character of the host's squad at <paramref name="at"/>, after <paramref name="gap"/> bare characters, so that each lands in a block
    /// of slots of its own.
    /// </summary>
    static CharacterId CrewMember(SimWorld world, PopulationSystem population, Vector3 at, int gap)
    {
        AddFillers(world, gap);
        var squad = world.Squads.Find(world.Players.Seats[0].Squad)!;
        var id = population.SpawnIntoPlayerSquad(world, squad.Id, "2-t", new Vector2(at.X, at.Z), new SpawnOptions(IgnoreCaps: true));
        Assert.False(id.IsNone);

        return id;
    }

    /// <summary>
    /// A job that sends the character to man the turret, given now.
    /// </summary>
    static void SendToTurret(SimWorld world, CharacterId who, string turret) =>
        ServerTown.Give(world, new AddJob([who], TaskType.ManATurretPlayerJob, turret) { Tick = world.Tick });

    /// <summary>
    /// Runs ticks until <paramref name="count"/> characters operate <paramref name="turret"/>, or the ticks run out.
    /// </summary>
    static void RunUntilOperated(SimWorld world, string turret, int count)
    {
        for (int tick = 0; tick < 600 && OperatorsOn(world, turret) < count; tick++) world.RunTick();
    }

    /// <summary>
    /// The job list's operator count is the plain count of the characters on the machine, on one thread and on the workers over a table of several
    /// blocks: a turret that takes three, manned by two characters (in blocks of their own) takes a third, and by three takes no fourth. Catches a
    /// count that loses a block of slots or merges the blocks wrongly, in either direction at the limit.
    /// </summary>
    [Theory]
    [InlineData(1, 2)]
    [InlineData(1, 3)]
    [InlineData(4, 2)]
    [InlineData(4, 3)]
    public void The_operator_count_of_a_job_machine_is_the_plain_count(int threads, int operators)
    {
        var (world, population, _, _) = ServerTown.Started(null, threads, TurretRecords(), DecisionParts);
        using var _ = world;
        var turret = Build(world, "turret-b", ServerTown.SquadPosition(world, world.Players.Seats[0]) + new Vector3(60, 0, 0), OwnerOf(world));
        var at = world.Buildings.Find(turret)!.Position + new Vector3(10, 0, 0);
        var crew = Enumerable.Range(0, operators + 1).Select(_ => CrewMember(world, population, at, 1000)).ToList();
        AddFillers(world, Math.Max(0, 4100 - world.Characters.HighWater));
        world.Players.Seats[0].Selection.Clear();

        foreach (var member in crew.Take(operators)) SendToTurret(world, member, turret);
        RunUntilOperated(world, turret, operators);

        Assert.Equal(operators, OperatorsOn(world, turret));

        SendToTurret(world, crew[^1], turret);
        world.RunTicks(2 * ProductionSystem.JobCheckTicks + 2);

        Assert.Equal(Math.Min(operators + 1, TurretOperators), OperatorsOn(world, turret));
        Assert.Equal(operators < TurretOperators, world.Characters.Cold(crew[^1].Slot)!.OperateSite == turret);
    }

    #endregion

    #region The medic finder's unplaced slots

    /// <summary>
    /// How far a character may move between the patient grid's snapshot and now before the medic's finder cannot place it by the grid
    /// (<c>PatientGridJump</c>).
    /// </summary>
    const float GridJump = 50;

    /// <summary>
    /// The slots the medic world of <see cref="A_medic_finds_the_patients_the_grid_cannot_place_as_it_finds_those_it_can"/> puts its patients at: the
    /// last slot of a block each, in the second, the sixth and the eighth.
    /// </summary>
    static readonly int[] PatientSlots = [511, 2559, 4095];

    /// <summary>
    /// The finder's own test of a slot the grid cannot place (<c>FirstAidSystem.Unplaced</c>, private), taken as the delegate the finder hands to its
    /// parallel scan.
    /// </summary>
    static readonly Func<CharacterTable, int, bool> UnplacedByFinder = (typeof(FirstAidSystem)
        .GetMethod("Unplaced", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("FirstAidSystem.Unplaced is gone: point this test at the finder's test of an unplaced slot"))
        .CreateDelegate<Func<CharacterTable, int, bool>>();

    /// <summary>
    /// The rule the finder's test is documented to have, written out: the slot was born or died since the snapshot, or moved past the jump.
    /// </summary>
    static bool IsUnplaced(CharacterTable table, int slot) =>
        table.Previous[slot].Alive != table.Next[slot].Alive
        || (table.Previous[slot].Position - table.Next[slot].Position).LengthSquared() > GridJump * GridJump;

    /// <summary>
    /// A world of no systems holding <paramref name="slots"/> bare characters standing 1000 apart, on <paramref name="threads"/> threads.
    /// </summary>
    static SimWorld BareWorld(int slots, int threads)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var world = new SimWorld(new WorldSettings { Seed = 5, Threads = threads }, walk, []);
        for (int i = 0; i < slots; i++)
            world.Characters.Spawn(new CharacterHot { Position = new Vector3(i * 1000, 300, 0) }, new CharacterCold { Name = "bare" }, 0);

        return world;
    }

    /// <summary>
    /// The medic finder's scan for the slots the grid cannot place (its own test, run on the workers in blocks of 512 slots) returns the slots a
    /// plain loop over the table finds, ascending, over a table of ten blocks: characters that moved past the jump, that moved just under it, that
    /// died, at the first and last slot of a block, at both sides of each boundary and at the end of the table. Catches a block dropped or run
    /// twice, a boundary slot lost, the order broken, or a part of the finder's test missing.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void The_scan_for_unplaced_slots_finds_what_a_plain_loop_finds(int threads)
    {
        const int slots = 5000;
        using var world = BareWorld(slots, threads);
        var table = world.Characters;
        int[] moved = [0, 1, 511, 512, 513, 1023, 1024, 2047, 2048, 4095, 4096, 4097, slots - 1];
        int[] almost = [2, 510, 1025, 4094];
        int[] died = [300, 1536, 3000, 4608];
        foreach (int s in moved) table.Next[s].Position += new Vector3(GridJump + 1, 0, 0);
        foreach (int s in almost) table.Next[s].Position += new Vector3(GridJump - 1, 0, 0);
        foreach (int s in died) table.Next[s].Alive = false;
        var expected = new List<int>();
        for (int s = 0; s < table.HighWater; s++)
        {
            if (IsUnplaced(table, s)) expected.Add(s);
        }

        var found = new SlotFinder().Find(world, UnplacedByFinder);

        Assert.Equal(moved.Length + died.Length, expected.Count);
        Assert.Equal(expected, found);
    }

    /// <summary>
    /// A medic with a first aid kit at slot 0 and three hurt patients at <see cref="PatientSlots"/>, bare characters between, all 20000 apart, and
    /// one tick run so the patient grid has them there. The first <paramref name="teleported"/> patients stand beside the medic (30, 40 and 50
    /// away): from the start when <paramref name="before"/> (the grid places them), else put there after the tick (the grid still has them far off:
    /// only the finder's scan for unplaced slots places them).
    /// </summary>
    static (SimWorld World, FirstAidSystem Aid, CharacterId Medic) MedicTown(int threads, int teleported, bool before)
    {
        var items = new ItemFactory(FirstAidTests.KitDatabase(), BodyFixtures.BaseGame);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var aid = new FirstAidSystem(BodyFixtures.BaseGame, BodyOptions.Default, items, new FirstAidSettings { AutoNpcs = false });
        var world = new SimWorld(new WorldSettings { Seed = 5, Threads = threads, PublishSnapshots = false, MinPartitionSize = 1 }, walk,
            [new PlayerSystem(), aid]);
        world.Squads.Add(new Squad { Id = 0, TemplateId = "t" });
        var medic = Person(world, items, 0, new Vector3(0, 300, 0), medic: true);
        var patients = new List<CharacterId>();
        foreach (var (slot, hurt) in PatientSlots.Zip([0.8f, 0.3f, 0.5f]))
        {
            int k = patients.Count;
            var at = before && k < teleported ? BesideMedic(k) : new Vector3((k + 1) * 20000, 300, 0);
            AddFillers(world, slot - world.Characters.HighWater);
            patients.Add(Person(world, items, k + 1, at, hurt: hurt));
        }

        world.RunTick();
        if (!before)
        {
            for (int k = 0; k < teleported; k++) world.Characters.Next[patients[k].Slot].Position = BesideMedic(k);
        }

        return (world, aid, medic);
    }

    /// <summary>
    /// The place of the <paramref name="k"/>th patient beside the medic, 30, 40 or 50 away.
    /// </summary>
    static Vector3 BesideMedic(int k) => new(30 + 10 * k, 300, 0);

    /// <summary>
    /// A player character of squad 0 at <paramref name="at"/>; the medic carries a first aid kit; a patient has a leg wound of <paramref
    /// name="hurt"/> (the flesh left, as a fraction).
    /// </summary>
    static CharacterId Person(SimWorld world, ItemFactory items, int n, Vector3 at, bool medic = false, float hurt = 1)
    {
        var inventory = new Inventory();
        if (medic) inventory.Add(items.Create("72-t")!);
        var stats = new CharacterStats();
        stats[StatsEnumerated.Medic] = 50;
        stats[StatsEnumerated.Strength] = 50;
        var body = MedicalState.Create(BodyFixtures.Human, 50);
        body.Parts[BodyFixtures.RLeg].Flesh = body.Parts[BodyFixtures.RLeg].MaxHp * hurt;
        var cold = new CharacterCold
        {
            Name = "P" + n, Race = BodyFixtures.Human, Stats = stats, Medical = body, Inventory = inventory, IsPlayer = true,
        };
        var hot = new CharacterHot { Position = at, MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle };
        var id = world.Characters.Spawn(hot, cold, 0);
        world.Squads.Find(0)!.Members.Add(id);

        return id;
    }

    /// <summary>
    /// What the medic's Medic job entry is worth (<see cref="FirstAidSystem.JobEntryScore"/>: the best patient the finder gives).
    /// </summary>
    static float EntryScore(int threads, int teleported, bool before)
    {
        var (world, aid, medic) = MedicTown(threads, teleported, before);
        using var _ = world;

        return aid.JobEntryScore(world, medic.Slot, TaskType.JobMedic);
    }

    /// <summary>
    /// A medic whose patients stand beside it since the grid was made (so only the finder's scan for unplaced slots places them, in the last slot
    /// of the second, sixth and eighth block) values its Medic job as it does when the grid has them, on one thread and on four, and the more of
    /// them stand there the more it is worth (the last hurt most). Catches a scan that misses the patients of the later blocks or of a block's last
    /// slot.
    /// </summary>
    [Fact]
    public void A_medic_finds_the_patients_the_grid_cannot_place_as_it_finds_those_it_can()
    {
        float best = EntryScore(1, 3, before: true);
        float onlyFirst = EntryScore(1, 1, before: true);
        float one = EntryScore(1, 3, before: false);
        float four = EntryScore(4, 3, before: false);

        Assert.True(onlyFirst > 0, "the first patient is found");
        Assert.True(best > onlyFirst, "a better patient in a later block counts");
        Assert.Equal(best, one);
        Assert.Equal(best, four);
    }

    #endregion
}
