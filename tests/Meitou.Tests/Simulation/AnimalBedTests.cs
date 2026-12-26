using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Aggro;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using SimWorld = Meitou.Simulation.World;
using static Meitou.Tests.Bodies.BodyFixtures;

namespace Meitou.Tests.Simulation;

/// <summary>
/// When a player's animal gets out of a bed on its own (docs/game/ai-tasks.md "Animals in beds"): not while it is wounded, so that it heals in the
/// bed it was laid in.
/// </summary>
public class AnimalBedTests
{
    /// <summary>
    /// An order owner that is never asked to run anything.
    /// </summary>
    sealed class NoOwner : IOrderOwner
    {
        public OrderCheck CanRun(SimWorld world, int slot, OrderEntry order) => default;

        public void Start(SimWorld world, int slot, OrderEntry order)
        {
        }
    }

    /// <summary>
    /// A healthy animal of the player's, or an NPC's.
    /// </summary>
    static CharacterCold Animal(SimWorld world, bool isPlayer = true)
    {
        var cold = new CharacterCold
        {
            Name = "Dog", Race = Human, Stats = new CharacterStats(), Medical = Healthy(), Inventory = new(), IsPlayer = isPlayer,
            Fighter = new Fighter(null) { IsAnimal = true },
        };
        world.Characters.Spawn(new CharacterHot { Position = new Vector3(100, 0, 100), Task = (byte)CharacterTask.Idle }, cold, 0);

        return cold;
    }

    /// <summary>
    /// Sets the maximum of the animal's chest to <paramref name="max"/> and its health to <paramref name="flesh"/>.
    /// </summary>
    static void SetChest(CharacterCold cold, float max, float flesh)
    {
        var chest = cold.Medical!.Parts.First(p => p.Template.StringId == Chest.StringId);
        chest.BaseHp *= max / chest.MaxHp;
        chest.Flesh = flesh;
    }

    /// <summary>
    /// A part counts as wounded by its share of its own maximum: 130 is healed for a part of 140 and a wound for one of 170.
    /// </summary>
    [Theory]
    [InlineData(100, 75, false)]
    [InlineData(100, 95, true)]
    [InlineData(170, 130, false)]
    [InlineData(140, 130, true)]
    public void A_wounded_animal_stays_in_the_bed_until_it_has_healed(float max, float flesh, bool leaves)
    {
        using var world = SyntheticTown.World(1, 1);
        var dog = Animal(world);
        SetChest(dog, max, flesh);

        Assert.Equal(leaves, Repertoire.CanLeaveBed(world, dog));
    }

    /// <summary>
    /// An order gets a wounded animal up.
    /// </summary>
    [Fact]
    public void An_order_gets_a_wounded_animal_up()
    {
        using var world = SyntheticTown.World(1, 1);
        var dog = Animal(world);
        SetChest(dog, 100, 50);
        Assert.False(Repertoire.CanLeaveBed(world, dog));

        dog.OrderQueue.Add(new OrderEntry(TaskType.MoveCusOrdered, new NoOwner()));

        Assert.True(Repertoire.CanLeaveBed(world, dog));
    }

    /// <summary>
    /// A wounded animal in a bed is stuck there while nobody is after it, one it only senses included, and gets up once it is attacked.
    /// </summary>
    [Fact]
    public void An_attack_gets_a_wounded_animal_up()
    {
        var relations = FactionRelations.Build([new FactionData { Id = "ours", Name = "ours" }, new FactionData { Id = "theirs", Name = "theirs" }]);
        relations.Set(0, 1, -100);
        relations.Set(1, 0, -100);
        var aggro = new AggroSystem(relations, new AggroSettings { AttackOnSight = false });
        var settings = new WorldSettings { Seed = 1, PublishSnapshots = false };
        using var world = new SimWorld(settings, new OpenGroundWalkability((_, _) => 0), [aggro]);
        var dog = Animal(world);
        var attacker = Animal(world, isPlayer: false);
        attacker.Faction = 1;
        SetChest(dog, 100, 50);
        dog.InSomething = HeldState.Bed;
        world.RunTicks(30);
        Assert.True(aggro.SensesOf(dog.Id.Slot)!.Enemies > 0);
        Assert.True(Repertoire.StuckInBed(world, dog));

        aggro.Provoke(world, dog.Id.Slot, attacker.Id.Slot, world.Tick + 100);

        Assert.False(Repertoire.StuckInBed(world, dog));
    }

    /// <summary>
    /// A crushed limb never heals, so it does not keep the animal in the bed.
    /// </summary>
    [Fact]
    public void A_crushed_limb_does_not_keep_the_animal_in_the_bed()
    {
        using var world = SyntheticTown.World(1, 1);
        var dog = Animal(world);
        var arm = dog.Medical!.Parts.First(p => p.Template.StringId == LeftArm.StringId);
        arm.Flesh = arm.MaxHp * 0.2f;
        Assert.False(Repertoire.CanLeaveBed(world, dog));

        arm.Limb = LimbState.Crushed;

        Assert.True(Repertoire.CanLeaveBed(world, dog));
    }

    /// <summary>
    /// An NPC's animal stays however healthy it is, and with the fix off the player's does too, as in the original.
    /// </summary>
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void Only_a_player_animal_with_the_fix_on_gets_up_by_itself(bool isPlayer, bool fix, bool leaves)
    {
        using var world = SyntheticTown.World(1, 1);
        world.AnimalBedFix = fix;

        Assert.Equal(leaves, Repertoire.CanLeaveBed(world, Animal(world, isPlayer)));
    }
}
