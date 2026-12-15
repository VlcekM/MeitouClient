using System.Numerics;
using Meitou.Data;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using static Meitou.Tests.Bodies.BodyFixtures;
using static Meitou.Tests.Combat.CombatFixtures;
using static Meitou.Tests.Combat.DuelFixture;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Combat;

/// <summary>
/// A mod's own gun (docs/modding.md "Shots"): its bolts fly and hit through the game's bolt pipeline, a harpoon alerts its target as a turret's
/// does, and the turret's target choice, aim, line of fire and gunner flag answer for it.
/// </summary>
public class ModShotTests
{
    /// <summary>
    /// The shot speed, range and damage of the bolts fired here.
    /// </summary>
    const float Speed = 400, Range = 800, Damage = 30;

    /// <summary>
    /// The combat system with the alerts a shot runs (<see cref="RetaliationSystem"/>) and the senses they force.
    /// </summary>
    static SimWorld Armed(out CombatSystem combat, out AggroSystem aggro)
    {
        combat = new CombatSystem(KatanaTechniques(), Constants, BaseGame, BodyOptions.Default, Lengths, new CombatOptions { RecordLog = true });
        aggro = Senses(combat);
        var settings = new WorldSettings { Seed = 3, Threads = 1, PublishSnapshots = false };
        return new SimWorld(settings, new OpenGroundWalkability((_, _) => 150), [combat, new RetaliationSystem(combat), aggro]);
    }

    static CharacterId Put(SimWorld world, int faction, Vector3 at)
    {
        var cold = new Combatant { Toughness = 100 }.MakeCold();
        cold.Faction = faction;
        return world.Characters.Spawn(new CharacterHot { Position = at, Health = 100 }, cold, 0);
    }

    /// <summary>
    /// A bolt from 10 units above <paramref name="shooter"/> aimed where the game's gun would aim at <paramref name="target"/>.
    /// </summary>
    static ModBolt Aimed(SimWorld world, CharacterId shooter, CharacterId target)
    {
        var from = world.Characters.Previous[shooter.Slot].Position + new Vector3(0, 10, 0);
        var aim = CombatSystem.GunAim(world, target.Slot, from, Speed)!.Value;
        return new ModBolt(shooter.Slot, target.Slot, from, aim - from, Speed, Range, Damage);
    }

    [Fact]
    public void A_mod_bolt_flies_and_hits_its_target_as_the_shooters_bolt()
    {
        using var world = Armed(out var combat, out _);
        var shooter = Put(world, 0, new Vector3(1000, 150, 1000));
        var target = Put(world, 1, new Vector3(1200, 150, 1000));
        world.RunTick();

        int id = combat.ModShot(world, Aimed(world, shooter, target));
        Assert.True(id >= 0);
        Assert.Equal(1, combat.ProjectilesFired);

        int ticks = 0;
        while (ticks < 90 && !combat.Log.Any(e => e.Ranged))
        {
            world.RunTick();
            ticks++;
        }

        var hit = Assert.Single(combat.Log, e => e.Ranged);
        Assert.True(hit.Intended);
        Assert.Equal(shooter.Slot, hit.Attacker);
        Assert.Equal(target.Slot, hit.Defender);
        Assert.True(hit.Pierce > 0);
        Assert.Equal(1, combat.StateOf(target).Taken);
        Assert.Equal(1, combat.StateOf(shooter).Landed);
    }

    [Fact]
    public void A_mod_shot_without_a_shooter_a_target_or_a_way_to_fly_fires_nothing()
    {
        using var world = Armed(out var combat, out _);
        var shooter = Put(world, 0, new Vector3(1000, 150, 1000));
        var target = Put(world, 1, new Vector3(1200, 150, 1000));
        world.RunTick();
        var bolt = Aimed(world, shooter, target);

        Assert.Equal(-1, combat.ModShot(world, bolt with { Shooter = -1 }));
        Assert.Equal(-1, combat.ModShot(world, bolt with { Target = 999 }));
        Assert.Equal(-1, combat.ModShot(world, bolt with { Target = shooter.Slot }));
        Assert.Equal(-1, combat.ModShot(world, bolt with { Direction = Vector3.Zero }));
        Assert.Equal(-1, combat.ModShot(world, bolt with { Direction = new Vector3(float.NaN, 0, 1) }));
        Assert.Equal(-1, combat.ModShot(world, bolt with { Speed = 0 }));
        Assert.Equal(0, combat.ProjectilesFired);
    }

    [Fact]
    public void A_mod_turret_shot_puts_its_shooter_on_the_targets_list_until_the_mod_ends_it()
    {
        using var world = Armed(out var combat, out var aggro);
        var shooter = Put(world, 0, new Vector3(1000, 150, 1000));
        var target = Put(world, 1, new Vector3(1200, 150, 1000));
        world.RunTick();
        var bolt = Aimed(world, shooter, target);
        Assert.Equal(0, combat.FightThreat(world, target.Slot, null));

        // A crossbow's bolt alerts nobody at the shot.
        combat.ModShot(world, bolt);
        Assert.Equal(0, combat.FightThreat(world, target.Slot, null));

        // A harpoon puts its shooter on the target's engaged list (a threat to it) and the target senses the shooter.
        combat.ModShot(world, bolt with { Turret = true });
        Assert.True(combat.FightThreat(world, target.Slot, null) > 0);
        Assert.True(aggro.SensesOf(target.Slot)!.IndexOf(shooter.Slot, shooter.Generation) >= 0);

        combat.ModShotOver(world, shooter.Slot, target);
        Assert.Equal(0, combat.FightThreat(world, target.Slot, null));

        combat.ModShot(world, bolt with { Turret = true });
        Assert.True(combat.FightThreat(world, target.Slot, null) > 0);
    }

    [Fact]
    public void The_gun_aim_leads_a_live_target_and_is_null_for_no_character()
    {
        using var world = Armed(out _, out _);
        var target = Put(world, 1, new Vector3(1200, 150, 1000));
        world.RunTick();

        var muzzle = new Vector3(1000, 160, 1000);
        var aim = CombatSystem.GunAim(world, target.Slot, muzzle, Speed);
        Assert.NotNull(aim);
        Assert.True(aim.Value.Y > 150);
        Assert.Equal(1200, aim.Value.X, 0.01f);

        Assert.Null(CombatSystem.GunAim(world, -1, muzzle, Speed));
        Assert.Null(CombatSystem.GunAim(world, world.Characters.HighWater, muzzle, Speed));
    }

    /// <summary>
    /// The combat system alone: without senses or faction relations a gunner takes another faction for an enemy, its own for a friend.
    /// </summary>
    static SimWorld Bare(out CombatSystem combat)
    {
        combat = new CombatSystem(KatanaTechniques(), Constants, BaseGame, BodyOptions.Default, Lengths, new CombatOptions());
        var settings = new WorldSettings { Seed = 3, Threads = 1, PublishSnapshots = false };
        return new SimWorld(settings, new OpenGroundWalkability((_, _) => 150), [combat]);
    }

    [Fact]
    public void The_gun_target_is_a_hostile_in_range_and_none_without_one()
    {
        using var world = Bare(out var combat);
        var gunner = Put(world, 0, new Vector3(1000, 150, 1000));
        var friend = Put(world, 0, new Vector3(1100, 150, 1000));
        world.RunTick();
        var at = new Vector3(1000, 160, 1000);
        float yaw = MathF.PI / 2;

        Assert.Equal(-1, combat.GunTarget(world, gunner.Slot, at, yaw, 500, CharacterId.None));

        var hostile = Put(world, 1, new Vector3(1300, 150, 1000));
        world.RunTick();
        Assert.Equal(hostile.Slot, combat.GunTarget(world, gunner.Slot, at, yaw, 500, CharacterId.None));
        Assert.Equal(-1, combat.GunTarget(world, gunner.Slot, at, yaw, 100, CharacterId.None));
        Assert.Equal(-1, combat.GunTarget(world, -1, at, yaw, 500, CharacterId.None));
        Assert.NotEqual(friend.Slot, combat.GunTarget(world, gunner.Slot, at, yaw, 500, CharacterId.None));
    }

    [Fact]
    public void The_gun_line_is_held_by_a_friend_in_the_way()
    {
        using var world = Bare(out var combat);
        var gunner = Put(world, 0, new Vector3(1000, 150, 1000));
        var target = Put(world, 1, new Vector3(1300, 150, 1000));
        world.RunTick();
        var from = new Vector3(1000, 160, 1000);
        var to = CombatSystem.GunAim(world, target.Slot, from, Speed)!.Value;

        Assert.True(combat.GunLineClear(world, gunner.Slot, target.Slot, from, to, 500));

        Put(world, 0, new Vector3(1150, 150, 1000));
        world.RunTick();
        Assert.False(combat.GunLineClear(world, gunner.Slot, target.Slot, from, to, 500));
        Assert.False(combat.GunLineClear(world, -1, target.Slot, from, to, 500));
    }

    [Fact]
    public void A_mod_gun_makes_its_character_a_gunner_and_its_end_makes_it_none()
    {
        using var world = Bare(out var combat);
        combat.TurretGuns = new TurretCatalog(new GameDatabase());
        var manned = Put(world, 0, new Vector3(1000, 150, 1000));
        var other = Put(world, 0, new Vector3(1100, 150, 1000));
        var cold = world.Characters.Cold(manned.Slot)!;
        cold.ModGun = "a mod's gun";

        world.RunTicks(3);
        Assert.Equal("a mod's gun", cold.Gunning);
        Assert.True(CombatSystem.RangedCombatMode(cold));
        Assert.Null(world.Characters.Cold(other.Slot)!.Gunning);

        cold.ModGun = null;
        world.RunTick();
        Assert.Null(cold.Gunning);
    }
}
