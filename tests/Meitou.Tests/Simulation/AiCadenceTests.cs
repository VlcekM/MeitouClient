using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The AI package cadence (<see cref="PackageCadence"/>, <see cref="AiSettings.PackageEveryTicks"/>, docs/simulation.md "Server scaling"): a single
/// player's world does the whole pass on one beat every 30 ticks, a server's spreads it over the period, each squad and each town's places once in it,
/// and the town's turrets are still never claimed twice.
/// </summary>
public class AiCadenceTests
{
    #region Worlds

    /// <summary>
    /// The package pass's period in ticks (<see cref="AiSettings.PackageEveryTicks"/>).
    /// </summary>
    const int Period = 30;

    /// <summary>
    /// A world with no systems: a server's (default scaling) when <paramref name="server"/> is set, else a single player's.
    /// </summary>
    static SimWorld World(ServerScaling? server)
    {
        var settings = new WorldSettings { Seed = 2, Threads = 1, PublishSnapshots = false, Server = server };
        return new SimWorld(settings, new OpenGroundWalkability((_, _) => 150), []);
    }

    /// <summary>
    /// A squad with id <paramref name="id"/> (not added to a world: the cadence reads its id only).
    /// </summary>
    static Squad SquadOf(int id) => new() { Id = id, TemplateId = "t" };

    /// <summary>
    /// The squad ids the cadence is tried with: small, round the period, large and one with the sign bit set (masked off by the cadence).
    /// </summary>
    static readonly int[] SquadIds = [0, 1, 2, 7, 29, 30, 31, 59, 1234, int.MaxValue, -5];

    #endregion

    #region Package pass

    /// <summary>
    /// A single player's world (no server settings, or with the spread off) does the whole package pass on one beat every 30 ticks, as it did before
    /// the server's cadence: the claims' reservation and every squad's update land on the same tick, whatever the squad's id, and three ticks in 90.
    /// Catches the spread reaching a world that has no server, or a beat that moved.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_single_players_package_pass_runs_on_one_beat_every_period(bool serverWithoutSpread)
    {
        using var world = World(serverWithoutSpread ? new ServerScaling { PackageSpread = false } : null);
        var beats = new List<long>();

        for (int tick = 0; tick < Period * 3; tick++)
        {
            var cadence = new PackageCadence(world, Period);
            bool beat = world.Beat(world.Every(Period), TickPhases.AiPackages);

            Assert.False(cadence.Spread);
            Assert.Equal(beat, cadence.Reserves);
            Assert.All(SquadIds, id => Assert.Equal(beat, cadence.Due(SquadOf(id))));
            if (beat) beats.Add(world.Tick);

            world.RunTick();
        }

        Assert.Equal(3, beats.Count);
        Assert.Equal([Period, Period], beats.Zip(beats.Skip(1), (a, b) => (int)(b - a)));
    }

    /// <summary>
    /// A server's world runs each squad's package update exactly once in a period, on the tick of its own offset (its id modulo the period from the
    /// beat), the claims' reservation once on the beat, and the places' slice number takes every value from 0 to 29 once, 0 on the beat. Catches a
    /// squad updated twice or never in a period, two squads on one offset that should differ, or a slice skipped or repeated.
    /// </summary>
    [Fact]
    public void A_servers_package_pass_runs_each_squad_and_each_slice_once_per_period()
    {
        using var world = World(new ServerScaling());
        var dueTicks = SquadIds.ToDictionary(id => id, _ => new List<long>());
        var slices = new List<int>();
        var reserves = new List<long>();

        for (int tick = 0; tick < Period * 3; tick++)
        {
            var cadence = new PackageCadence(world, Period);

            Assert.True(cadence.Spread);
            Assert.Equal(Period, cadence.Period);
            slices.Add(cadence.Slice);
            if (cadence.Reserves) reserves.Add(world.Tick);

            foreach (var (id, ticks) in dueTicks)
            {
                if (cadence.Due(SquadOf(id))) ticks.Add(world.Tick);
            }

            world.RunTick();
        }

        Assert.Equal(3, reserves.Count);
        Assert.All(dueTicks, due => Assert.Equal(3, due.Value.Count));
        Assert.All(dueTicks, due => Assert.Equal([Period, Period], due.Value.Zip(due.Value.Skip(1), (a, b) => (int)(b - a))));
        Assert.All(dueTicks, due => Assert.Equal((TickPhases.AiPackages + (due.Key & int.MaxValue) % Period) % Period, due.Value[0] % Period));
        Assert.Equal(TickPhases.AiPackages % Period, reserves[0] % Period);

        for (int period = 0; period < 3; period++)
            Assert.Equal(Enumerable.Range(0, Period), slices.Skip(period * Period).Take(Period).Order());

        Assert.All(reserves, tick => Assert.Equal(0, slices[(int)tick]));
    }

    /// <summary>
    /// Ids that differ by less than the period are spread over different ticks (the point of the spread): 30 squads of consecutive ids are due on 30
    /// different ticks of a period, and on a single player's world all on one.
    /// </summary>
    [Fact]
    public void A_servers_squads_of_consecutive_ids_are_due_on_different_ticks()
    {
        int DueTicks(ServerScaling? server)
        {
            using var world = World(server);
            var ticks = new HashSet<long>();

            for (int tick = 0; tick < Period; tick++)
            {
                var cadence = new PackageCadence(world, Period);
                if (Enumerable.Range(100, Period).Any(id => cadence.Due(SquadOf(id)))) ticks.Add(world.Tick);

                world.RunTick();
            }

            return ticks.Count;
        }

        Assert.Equal(Period, DueTicks(new ServerScaling()));
        Assert.Equal(1, DueTicks(null));
    }

    #endregion

    /// <summary>
    /// The ticks, over three periods, on which the AI system updates each of <paramref name="squads"/> squads that have a board (seen by the squad's
    /// <see cref="Squad.Resume"/> flag, which an update clears and which the test sets again after every tick).
    /// </summary>
    static List<long>[] UpdateTicks(ServerScaling? server, int squads)
    {
        using var world = World(server);
        var ai = new AiSystem(new PopulationData { Db = new GameDatabase(), Sites = [], Factions = [], Relations = FactionRelations.Build([]) });
        var added = new List<Squad>();

        for (int i = 0; i < squads; i++)
        {
            var squad = new Squad { Id = world.Squads.NextId(), TemplateId = "t", Ai = new Blackboard([]) };
            world.Squads.Add(squad);
            added.Add(squad);
        }

        var updates = added.Select(_ => new List<long>()).ToArray();
        for (int tick = 0; tick < Period * 3; tick++)
        {
            foreach (var squad in added) squad.Resume = true;

            ai.SlowWorld(world);

            for (int i = 0; i < added.Count; i++)
            {
                if (!added[i].Resume) updates[i].Add(world.Tick);
            }

            world.RunTick();
        }

        return updates;
    }

    /// <summary>
    /// The AI system's own pass (<see cref="AiSystem.SlowWorld"/>) is the cadence's: in a single player's world every squad with a board is updated
    /// on the same tick of each period (as before the server's cadence), on a server each exactly once a period on a tick of its own.
    /// </summary>
    [Fact]
    public void The_ai_updates_every_squad_on_one_beat_in_a_single_players_world_and_each_once_a_period_on_a_server()
    {
        var single = UpdateTicks(null, 8);
        var server = UpdateTicks(new ServerScaling(), 8);

        Assert.All(single, ticks => Assert.Equal(single[0], ticks));
        Assert.Equal(3, single[0].Count);
        Assert.All(server, ticks => Assert.Equal(3, ticks.Count));
        Assert.All(server, ticks => Assert.Equal([Period, Period], ticks.Zip(ticks.Skip(1), (a, b) => (int)(b - a))));
        Assert.Equal(8, server.Select(ticks => ticks[0] % Period).Distinct().Count());
    }

    #region Town places

    /// <summary>
    /// A database with one town record, which every placed town here is of.
    /// </summary>
    static GameDatabase TownDatabase()
    {
        var file = new FcsFile();
        file.Records.Add(SyntheticTown.Rec("30-t", FcsRecordType.Town, "Test Town"));
        var db = new GameDatabase();
        db.Apply(file, "towns.mod");
        return db;
    }

    /// <summary>
    /// A population of <paramref name="towns"/> towns of the test town record, town <c>n</c> holding the buildings <paramref name="buildings"/> gives
    /// for it.
    /// </summary>
    static PopulationData TownsOf(int towns, Func<int, List<TownBuilding>> buildings)
    {
        var placements = Enumerable.Range(0, towns).Select(n => new TownPlacement($"inst{n}", "30-t", new Vector3(1000 + n * 700, 300, 2000), null));
        var byInstance = Enumerable.Range(0, towns).ToDictionary(n => $"inst{n}", buildings);
        return PopulationData.Create(TownDatabase(), placements, buildings: byInstance);
    }

    /// <summary>
    /// A plain building of town <paramref name="town"/> at its centre.
    /// </summary>
    static TownBuilding PlainBuilding(int town) => new($"plain{town}", "64-t", "Plain", new Vector3(1000 + town * 700, 300, 2000), 0, false, false, []);

    /// <summary>
    /// A squad of the town <paramref name="site"/> that the AI looks at (a board with that town).
    /// </summary>
    static void AddTownSquad(SimWorld world, int site)
    {
        var squad = new Squad { Id = world.Squads.NextId(), TemplateId = "t", Ai = new Blackboard([]) { Town = site } };
        world.Squads.Add(squad);
    }

    /// <summary>
    /// A server finds each looked-at town's places once in a period: on the slice its number leaves modulo 30 (towns 0 to 9 and 30 to 39 on slices 0 to
    /// 9, and so on), the places' objects replaced on that slice only. Catches a town found twice in a period, in a slice that is not its own, or never.
    /// </summary>
    [Fact]
    public void A_servers_town_places_are_found_once_per_period_each_on_its_own_slice()
    {
        const int towns = 40;
        using var world = World(new ServerScaling());
        var data = TownsOf(towns, n => [PlainBuilding(n)]);
        var ai = new AiSystem(data);
        var index = new TownPlaceIndex(data);
        for (int site = 0; site < towns; site++) AddTownSquad(world, site);

        world.RunTick();
        var foundOn = Enumerable.Range(0, towns).ToDictionary(site => site, _ => new List<int>());

        for (int tick = 0; tick < Period; tick++)
        {
            var cadence = new PackageCadence(world, Period);
            var before = Enumerable.Range(0, towns).Select(index.Of).ToArray();

            index.RefreshSlice(world, ai, cadence.Slice, cadence.Period);

            for (int site = 0; site < towns; site++)
            {
                if (index.Has(site) && !ReferenceEquals(before[site], index.Of(site))) foundOn[site].Add(cadence.Slice);
            }

            world.RunTick();
        }

        Assert.All(foundOn, found => Assert.Equal([found.Key % Period], found.Value));
    }

    #endregion

    #region Turrets

    /// <summary>
    /// A town of two turrets, one at x 1000 and one at x 1100, and the turret post a building of the test town record would have.
    /// </summary>
    static PopulationData TurretTown() => TownsOf(1, _ =>
    [
        new TownBuilding("tower0", "64-t", "Tower", new Vector3(1000, 300, 2000), 0, false, false, [])
            { Turret = new TurretPost(new Vector3(1000, 300, 2000), 0, 10, "", null) },
        new TownBuilding("tower1", "64-t", "Tower", new Vector3(1100, 300, 2000), 0, false, false, [])
            { Turret = new TurretPost(new Vector3(1100, 300, 2000), 0, 10, "", null) },
    ]);

    /// <summary>
    /// A squad of the town 0 with one member, a gunner whose list has the "man a turret" goal all day, standing at x <paramref name="x"/>.
    /// </summary>
    static Squad GunnerSquad(SimWorld world, float x)
    {
        var task = new AiTask("man-t", "Man a turret", TaskType.ManATurret, TaskPriority.NonUrgent, TaskTargetType.Specific, 0);
        IReadOnlyList<AiGoal> goals = [new AiGoal(task, 0, 100, 1)];
        var package = new AiPackage { Id = "turret-t", Name = "Turret", Roles = [goals, goals, goals, goals, goals] };
        var board = new Blackboard([new SlottedPackage(0, package)]) { Town = 0 };
        board.Update();
        var squad = new Squad { Id = world.Squads.NextId(), TemplateId = "t", Ai = board };
        world.Squads.Add(squad);
        var cold = new Combat.Combatant { Name = "gunner" }.MakeCold();
        cold.SquadId = squad.Id;
        cold.Ai = new AiMind { Squad = squad };
        var id = world.Characters.Spawn(new CharacterHot { Position = new Vector3(x, 300, 2030), Health = 100 }, cold, 0);
        squad.Members.Add(id);
        squad.Leader = id;
        return squad;
    }

    /// <summary>
    /// Moves a squad's only member to x <paramref name="x"/>.
    /// </summary>
    static void MoveTo(SimWorld world, Squad squad, float x) => world.Characters.Place(squad.Members[0].Slot, new Vector3(x, 300, 2030), 0);

    /// <summary>
    /// The turrets the squads' members hold, one entry per claim.
    /// </summary>
    static List<int> Held(params Squad[] squads) => squads.SelectMany(squad => squad.Ai!.TurretClaims.Values).ToList();

    /// <summary>
    /// Two squads whose gunners both stand next to the first turret claim two different turrets in one pass, whether the squads claim in one pass (a
    /// single player's) or one at a time over the period with the others' holds kept (a server's, <see cref="ServerScaling.PackageSpread"/>); and in
    /// the next period, with the gunners swapped over, no turret is held by two squads, on a server not even between one squad's new claim and the
    /// other's. Catches a turret double claimed.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Two_operators_never_claim_the_same_turret(bool spread)
    {
        using var world = World(spread ? new ServerScaling() : null);
        var claims = new TownPlaceClaims(TurretTown());
        var first = GunnerSquad(world, 1000);
        var second = GunnerSquad(world, 1005);
        Squad[] squads = [first, second];

        void AssertNoneHeldTwice()
        {
            var held = Held(squads);
            Assert.Equal(held.Count, held.Distinct().Count());
        }

        void Pass()
        {
            claims.Reserve(world, spread);

            foreach (var squad in squads)
            {
                claims.ClaimTurrets(world, squad.Ai!, squad);

                // Spread over the period the world runs between one squad's claim and the next's, so no turret may be held twice in between; in a
                // single pass the squads that have not claimed yet still hold the last pass's, which they drop when they claim.
                if (spread) AssertNoneHeldTwice();
            }

            AssertNoneHeldTwice();
        }

        Pass();

        Assert.Equal([0, 1], Held(first).Concat(Held(second)).Order());

        MoveTo(world, first, 1100);
        MoveTo(world, second, 1000);
        Pass();

        Assert.Equal([0, 1], Held(first).Concat(Held(second)).Order());
    }

    #endregion
}
