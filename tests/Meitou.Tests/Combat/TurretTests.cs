using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Combat;
using static Meitou.Tests.Bodies.BodyFixtures;
using static Meitou.Tests.Combat.CombatFixtures;
using static Meitou.Tests.Combat.DuelFixture;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Combat;

/// <summary>
/// Turrets (docs/game/combat.md "Turrets"): a gunner at a synthetic turret chooses hostiles, reloads, fires harpoons that hit, and learns.
/// </summary>
public class TurretTests
{
    /// <summary>
    /// A BUILDING whose <c>gun turret</c> is a GUN_DATA of three shots, 600 range: no turning parts, so it fires along its facing once aimed.
    /// </summary>
    static GameDatabase Turret()
    {
        var gun = new FcsRecord { StringId = "1-t", Flags = 0x10, Name = "gun", RecordType = FcsRecordType.GunData };
        gun.Ints["range"] = 600;
        gun.Ints["num shots"] = 3;
        gun.Floats["shot speed"] = 500;
        gun.Floats["reload time min"] = 1;
        gun.Floats["reload time max"] = 2;
        var building = new FcsRecord { StringId = "2-t", Flags = 0x10, Name = "turret", RecordType = FcsRecordType.Building };
        building.Floats["output rate"] = 40;
        building.References["gun turret"] = [new FcsReference("1-t", 0, 0, 0)];
        var file = new FcsFile();
        file.Records.AddRange([gun, building]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        return db;
    }

    /// <summary>
    /// A gunner of faction 0 at the turret (held where it stands, <see cref="CarriedTurret"/>) facing three fighters of faction 1 300 units off.
    /// </summary>
    static SimWorld Battery(int threads, out CombatSystem combat, out CharacterId gunner)
    {
        combat = new CombatSystem(KatanaTechniques(), Constants, BaseGame, BodyOptions.Default, Lengths, new CombatOptions { RecordLog = true })
        {
            TurretGuns = new TurretCatalog(Turret()),
        };
        var settings = new WorldSettings { Seed = 5, Threads = threads, PublishSnapshots = false };
        var world = new SimWorld(settings, new OpenGroundWalkability((_, _) => 150), [combat, new RetaliationSystem(combat)]);

        var at = new Vector3(1000, 150, 1000);
        var gc = new Combatant().MakeCold();
        gc.CarriedTurret = new CarriedTurret("t", "2-t") { Position = at, Yaw = MathF.PI / 2 };
        gunner = world.Characters.Spawn(new CharacterHot { Position = at, Health = 100 }, gc, 0);
        for (int k = 0; k < 3; k++)
        {
            var tc = new Combatant().MakeCold();
            tc.Faction = 1;
            world.Characters.Spawn(new CharacterHot { Position = new Vector3(1300 + 40 * k, 150, 1000 + 30 * k), Health = 100 }, tc, 0);
        }

        return world;
    }

    [Fact]
    public void A_gunner_fires_harpoons_that_hit_and_learns_turrets()
    {
        using var world = Battery(1, out var combat, out var gunner);
        world.RunTicks(600);

        var cold = world.Characters.Cold(gunner.Slot)!;
        Assert.Equal("t", cold.Gunning);
        Assert.True(combat.ProjectilesFired > 3);
        Assert.Contains(combat.Log, e => e.Ranged && e.Attacker == gunner.Slot && e.Pierce > 0);
        Assert.True(cold.Stats![StatsEnumerated.Turrets] > 0);
    }

    /// <summary>
    /// The state hashes of <see cref="Battery"/> at ticks 30, 150, 450 and 1050 (pinned in GoldenHashTests).
    /// </summary>
    internal static List<ulong> Hashes(int threads)
    {
        using var world = Battery(threads, out _, out _);
        var hashes = new List<ulong>();
        foreach (int n in new[] { 30, 120, 300, 600 })
        {
            world.RunTicks(n);
            hashes.Add(world.StateHash());
        }

        return hashes;
    }
}
