using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;
using static Meitou.Tests.Bodies.BodyFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The server's boss rules (docs/simulation.md "No boss assassination", "Boss guards").
/// </summary>
public class BossRulesTests
{
    /// <summary>
    /// A world with the rule on or off holding an assassin and an awake unique NPC it outskills.
    /// </summary>
    static (SimWorld World, int Assassin, int Boss) AssassinAndBoss(bool rule)
    {
        var settings = new WorldSettings { Seed = 3, PublishSnapshots = false, Server = new ServerScaling { NoBossAssassination = rule } };
        var world = new SimWorld(settings, new OpenGroundWalkability((_, _) => 0));

        var skilled = new CharacterStats();
        skilled[StatsEnumerated.Assassination] = 90;
        var assassin = world.Characters.Spawn(new CharacterHot { Position = Vector3.Zero, Health = 100 },
            new CharacterCold { Race = Human, Stats = skilled, IsPlayer = true }, 0);
        var boss = world.Characters.Spawn(new CharacterHot { Position = new Vector3(5, 0, 0), Health = 100 },
            new CharacterCold { Race = Human, Stats = new CharacterStats(), RecordId = "boss" }, 0);
        world.Uniques.TryClaim("boss");
        world.Uniques.Bind("boss", boss);

        return (world, assassin.Slot, boss.Slot);
    }

    [Fact]
    public void A_boss_is_knocked_out_or_kidnapped_as_anyone_without_the_rule()
    {
        var (world, assassin, boss) = AssassinAndBoss(rule: false);
        using var _ = world;

        Assert.False(CarrySystem.BossImmune(world, boss));
        Assert.True(CarrySystem.StealthKoChance(world, null, assassin, boss) > 0);
        Assert.True(CarrySystem.KidnapChance(world, assassin, boss) > 0);
    }

    [Fact]
    public void The_rule_leaves_no_stealth_knock_out_or_kidnap_chance_against_a_boss_but_not_against_others()
    {
        var (world, assassin, boss) = AssassinAndBoss(rule: true);
        using var _ = world;
        var nobody = world.Characters.Spawn(new CharacterHot { Position = new Vector3(9, 0, 0), Health = 100 },
            new CharacterCold { Race = Human, Stats = new CharacterStats() }, 0);

        Assert.True(CarrySystem.BossImmune(world, boss));
        Assert.Equal(0, CarrySystem.StealthKoChance(world, null, assassin, boss));

        // Below every roll: the kidnap's roll may be 0 and takes at roll <= chance.
        Assert.True(CarrySystem.KidnapChance(world, assassin, boss) < 0);
        Assert.False(CarrySystem.BossImmune(world, nobody.Slot));
        Assert.True(CarrySystem.StealthKoChance(world, null, assassin, nobody.Slot) > 0);
    }

    /// <summary>
    /// The unique CHARACTER leading the synthetic town's Patrol in the guard tests.
    /// </summary>
    const string Chief = "7-t";

    /// <summary>
    /// A server world with boss guards at twice their number and a one-hour respawn, holding the synthetic town with a house for each resident
    /// squad: one Patrol led by the unique <see cref="Chief"/> (guards 2 to 4 and 1, a dog) and the faction's folk (3 guards, no boss).
    /// </summary>
    static SimWorld GuardedTown()
    {
        var chief = SyntheticTown.Rec(Chief, FcsRecordType.Character, "Chief");
        chief.References["race"] = [SyntheticTown.Ref("1-t", 100)];
        chief.Bools["unique"] = true;
        var house = SyntheticTown.Rec("61-t", FcsRecordType.Building, "House");
        var db = SyntheticTown.Database(residentSquads: 1, extra: [chief, house],
            changePatrol: patrol => patrol.References["leader"] = [SyntheticTown.Ref(Chief, 1)]);
        var houses = Enumerable.Range(0, 3)
            .Select(i => new TownBuilding($"h{i}", "61-t", $"h{i}", SyntheticTown.Centre + new Vector3(40 * i, 0, 50), 0, false, false, [])
            {
                Zone = WorldLayout.ZoneOf(SyntheticTown.Centre.X, SyntheticTown.Centre.Z),
                CanHouse = true,
            })
            .ToList();
        var placements = new[] { new TownPlacement("inst", "30-t", SyntheticTown.Centre, null) };
        var data = PopulationData.Create(db, placements, buildings: new Dictionary<string, List<TownBuilding>> { ["inst"] = houses });

        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var settings = new WorldSettings
        {
            Seed = 5,
            PublishSnapshots = false,
            Server = new ServerScaling { BossGuardFactor = 2, BossGuardRespawnHours = 1 },
        };
        var systems = SyntheticTown.Standard(data, walk, StandardParts.Population | StandardParts.Movement,
            new PopulationSettings { CheckEveryTicks = 1 });
        var world = new SimWorld(settings, walk, systems.Systems);

        // A server loads the zones round its seats' characters: a clan seated from the test start stands in the town.
        systems.Population!.StartPlayer(world, NewGameStart.From(db.Find("40-t")!));
        world.RunTicks(2);
        ServerTown.JoinClan(world);
        return world;
    }

    /// <summary>
    /// The town's squad of <paramref name="templateId"/>, the one with a house (the seated clans' squads have none).
    /// </summary>
    static Squad Housed(SimWorld world, string templateId) =>
        Assert.Single(world.Squads.All, s => s.TemplateId == templateId && s.HomeBuilding is not null);

    /// <summary>
    /// The members of the town's squad of <paramref name="templateId"/> that are not dead, as their CHARACTER records.
    /// </summary>
    static List<string> Living(SimWorld world, string templateId)
    {
        var squad = Housed(world, templateId);
        var table = world.Characters;
        return [.. squad.Members.Select(m => table.Cold(m.Slot)!).Where(c => c.DiedTick < 0).Select(c => c.RecordId)];
    }

    /// <summary>
    /// Kills <paramref name="count"/> living guards (CHARACTER 2-t) of the Patrol.
    /// </summary>
    static void KillGuards(SimWorld world, int count)
    {
        var squad = Housed(world, "10-t");
        var table = world.Characters;
        foreach (var cold in squad.Members.Select(m => table.Cold(m.Slot)!).Where(c => c is { RecordId: "2-t", DiedTick: < 0 }).Take(count))
            cold.DiedTick = world.Tick;
    }

    [Fact]
    public void A_living_boss_at_home_has_its_guards_multiplied_and_made_again_after_the_wait()
    {
        using var world = GuardedTown();
        world.RunTicks(20);

        // Twice the most of each entry: 8 and 2 guards, 2 dogs, and the one Chief; the squad without a boss stays as made.
        var patrol = Living(world, "10-t");
        Assert.Equal(10, patrol.Count(r => r == "2-t"));
        Assert.Equal(2, patrol.Count(r => r == "4-t"));
        Assert.Equal(1, patrol.Count(r => r == Chief));
        Assert.Equal(3, Living(world, "12-t").Count);
        Assert.True(world.Uniques.Find(Chief)!.GuardsBoosted);

        // Three fall: none comes back before the hour is up, all do after it.
        KillGuards(world, 3);
        world.RunTicks(20);
        Assert.Equal(7, Living(world, "10-t").Count(r => r == "2-t"));

        world.GameHours += 1.5;
        world.RunTicks(20);
        Assert.Equal(10, Living(world, "10-t").Count(r => r == "2-t"));
        Assert.True(world.Uniques.Find(Chief)!.GuardsShortSince < 0);
    }

    [Fact]
    public void A_dead_boss_has_no_guards_made_again()
    {
        using var world = GuardedTown();
        world.RunTicks(20);

        KillGuards(world, 3);
        world.Uniques.Died(Chief, byPlayer: true);
        world.GameHours += 1.5;
        world.RunTicks(20);

        Assert.Equal(7, Living(world, "10-t").Count(r => r == "2-t"));
    }
}
