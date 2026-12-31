using System.Numerics;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using static Meitou.Tests.Combat.DuelFixture;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Combat;

/// <summary>
/// Rules of the fight loop beyond the formulas: reach, staggering, orders, the animation stance, and the downed.
/// </summary>
public class FightRulesTests
{
    [Fact]
    public void A_knocked_out_fighter_cannot_react_and_the_fight_ends()
    {
        using var world = NewWorld(6, 1, out var combat);
        var strong = new Combatant { Attack = 100, WeaponSkill = 100, Dexterity = 100, Strength = 100, Quality = 1 };
        var weak = new Combatant { Defence = 0, Toughness = 1, Attack = 1, WeaponSkill = 1 };
        var (a, b) = Pair(world, strong, weak);
        RunToEnd(world, a, b);
        Assert.True(Down(world, b));
        Assert.False(Down(world, a));
        int blows = combat.Log.Count;
        world.RunTicks(120);
        Assert.Equal(blows, combat.Log.Count);                       // no more blows at the downed
        Assert.False(combat.StateOf(a).Fighting);
        Assert.False(combat.StateOf(b).Fighting);
        // An order against the downed does nothing.
        world.Commands.Enqueue(new AttackOrder([a], b) { Tick = world.Tick });
        world.RunTicks(60);
        Assert.False(world.Characters.Cold(a.Slot)!.InCombat);
    }

    /// <summary>
    /// A, ordered onto B (its task target; <paramref name="picked"/>: by the player's pick, a focused attack), with C attacking it from the other
    /// side; each of another faction, standing where it is put.
    /// </summary>
    static (CharacterId A, CharacterId B, CharacterId C) Three(SimWorld world, float far, bool picked = false)
    {
        CharacterId Put(int faction, float x)
        {
            var cold = new Combatant().MakeCold();
            cold.Faction = faction;
            return world.Characters.Spawn(new CharacterHot { Position = new Vector3(1000 + x, 150, 1000), Health = 100 }, cold, 0);
        }
        CharacterId a = Put(0, 0);

        // A squad: a character without one runs no chooser and its queued order never starts.
        world.Squads.Add(new Squad { Id = 0, TemplateId = "t", Members = { a } });
        world.Characters.Cold(a.Slot)!.SquadId = 0;

        CharacterId b = Put(1, far);
        CharacterId c = Put(2, -14);
        world.Commands.Enqueue(new AttackOrder([a], b) { Picked = picked, Tick = world.Tick });
        world.Commands.Enqueue(new AttackOrder([c], a) { Tick = world.Tick });
        return (a, b, c);
    }

    /// <summary>
    /// A picked attack's target down (docs/game/combat.md "Leaving a fight", CombatClassAI update FUN_14060d6a0: only a focused fight, rows 5 and
    /// 61, ends with its target): the fight ends once a swing in progress reaches its end marker ("Pacing"), though another still attacks the
    /// fighter.
    /// </summary>
    [Fact]
    public void A_picked_attack_whose_target_drops_ends_its_fight_at_once()
    {
        using var world = NewWorld(6, 1, out var combat, new CombatOptions { TickMedical = false });
        var (a, b, c) = Three(world, 14, picked: true);
        world.RunTicks(10);
        Assert.Equal(b.Slot, combat.StateOf(a).TargetSlot);
        world.Characters.Cold(b.Slot)!.Medical!.KnockOut(600);
        for (int k = 0; k < 120 && combat.StateOf(a).AttackTech >= 0; k++) world.RunTicks(1);
        world.RunTicks(1);
        Assert.False(world.Characters.Cold(a.Slot)!.InCombat, "the picked target is down: the fight ends");
        Assert.Equal(a.Slot, combat.StateOf(c).TargetSlot);
    }

    [Fact]
    public void One_armed_fighter_wields_one_handed_back_weapon_and_drops_two_handed_back_weapon_to_hip()
    {
        static WeaponInstance Make(WeaponCategory cat, string name) => WeaponInstance.Create(0.5f, new Meitou.Data.Gameplay.Combat.WeaponData
        {
            StringId = name, Name = name, SkillCategory = (int)cat, Length = 20, WeightKg = 2, WeightMult = 1, CanBlock = true,
            CutDamageMultiplier = 1, MinCutDamageMult = 1, HumanDamageMult = 1, AnimalDamageMult = 1, RobotDamageMult = 1,
        }, null, null, CombatFixtures.Constants);

        var hipKatana = Make(WeaponCategory.Katanas, "hip-katana");
        foreach (var oneHanded in new[] { WeaponCategory.Katanas, WeaponCategory.Sabres, WeaponCategory.Blunt, WeaponCategory.Hackers })
        {
            var back = Make(oneHanded, $"back-{oneHanded}");
            foreach (var hip in new WeaponInstance?[] { null, hipKatana })
            {
                var f = new Fighter(hip, []) { BackWeapon = back };
                f.SetArms(right: true, left: false);
                Assert.Same(hip ?? back, f.Weapon);
                Assert.Equal(hip is null, f.WeaponIsBack);

                f.SetArms(right: false, left: true);
                Assert.Null(f.Weapon);
            }
        }

        foreach (var twoHanded in new[] { WeaponCategory.Heavy, WeaponCategory.Bow, WeaponCategory.Polearms })
        {
            var back = Make(twoHanded, $"back-{twoHanded}");
            var f = new Fighter(hipKatana, []) { BackWeapon = back };
            f.SetArms(right: true, left: true);
            Assert.Same(back, f.Weapon);

            f.SetArms(right: true, left: false);
            Assert.Same(hipKatana, f.Weapon);
            Assert.False(f.WeaponIsBack);
        }
    }

    /// <summary>
    /// Stumble clips stay recorded in <see cref="CombatSlot.StumbleClip"/> after <see cref="CombatSlot.StunUntil"/> passes;
    /// <see cref="CombatSystem.HeldBy"/> must unblock mod moves once <c>tick >= StunUntil</c>, matching every other stumble check in the simulation.
    /// </summary>
    [Fact]
    public void HeldBy_unblocks_mod_moves_once_stumble_expires()
    {
        var stumbled = CombatSlot.Fresh(0);
        stumbled.StumbleClip = 7;
        stumbled.StunUntil = 100;
        Assert.Equal(ModMoveBlock.Stumbling, CombatSystem.HeldBy(in stumbled, 99));
        Assert.Equal(ModMoveBlock.None, CombatSystem.HeldBy(in stumbled, 100));

        var stunned = CombatSlot.Fresh(0);
        stunned.StunUntil = 100;
        Assert.Equal(ModMoveBlock.Stunned, CombatSystem.HeldBy(in stunned, 99));
        Assert.Equal(ModMoveBlock.None, CombatSystem.HeldBy(in stunned, 100));
    }

    /// <summary>
    /// End-to-end check: after a fighter takes a staggering hit in combat and the stumble expires, <see cref="CombatSystem.ModMoveBlockOf"/>
    /// returns <see cref="ModMoveBlock.None"/> and <see cref="CombatSystem.ModMove"/> plays again even though <see cref="CombatSlot.StumbleClip"/>
    /// remains non-negative.
    /// </summary>
    [Fact]
    public void Mod_move_unblocks_after_combat_stumble_expires()
    {
        using var world = NewWorld(6, 1, out var combat, new CombatOptions { TickMedical = false });
        var expected = CombatMove.Clip("mod:swing", 0.5f);
        var ext = new SimulationExtensions();
        ext.CombatMoves.Add(new ModCombatMove("test", (_, _, _) => expected));
        combat.Extensions = ext;
        combat.StumbleChooser = (_, _, _, _, _) => (7, 0.5f);

        var strong = new Combatant { Attack = 50, WeaponSkill = 50, Dexterity = 50, Strength = 30, Quality = 0.5f };
        var defender = new Combatant { Defence = 0, Toughness = 30, Attack = 1, WeaponSkill = 1 };
        var (a, b) = Pair(world, strong, defender);

        // Fight until b is staggered by an interrupting hit.
        for (int k = 0; k < 600; k++)
        {
            world.RunTicks(1);
            var s = combat.StateOf(b);
            if (s.StumbleClip >= 0 && world.Tick < s.StunUntil && !s.Down) break;
        }

        var staggered = combat.StateOf(b);
        Assert.True(staggered.StumbleClip >= 0 && world.Tick < staggered.StunUntil, "expected defender to stumble in combat");
        Assert.Equal(ModMoveBlock.Stumbling, combat.ModMoveBlockOf(world, b));
        Assert.Null(combat.ModMove(world, b, world.Tick));

        // End the fight so b stands idle once the stumble finishes.
        world.Characters.Cold(a.Slot)!.Medical!.KnockOut(600);
        int wait = (int)Math.Max(1, staggered.StunUntil - world.Tick + 5);
        world.RunTicks(wait);

        Assert.True(combat.StateOf(b).StumbleClip >= 0, "StumbleClip stays set after natural stumble expiry");
        Assert.Equal(ModMoveBlock.None, combat.ModMoveBlockOf(world, b));
        Assert.Equal(expected, combat.ModMove(world, b, world.Tick));
    }
}
