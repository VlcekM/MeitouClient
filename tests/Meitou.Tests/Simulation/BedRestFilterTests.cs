using System.Numerics;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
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
/// A code mod's bed rest filter (<see cref="IBedRestFilter"/>, docs/modding.md "Bed rest") keeps a player's animal in its bed where it would get up
/// by itself for its jobs, and lets a wounded one up; an order still gets it up, and an animal the game holds anyway is not asked about.
/// </summary>
public class BedRestFilterTests
{
    /// <summary>
    /// A filter answering <see cref="Answer"/> (or throwing), counting its asks.
    /// </summary>
    sealed class Rest : IBedRestFilter
    {
        public bool? Answer { get; init; }

        public bool Throws { get; init; }

        public int Asked { get; private set; }

        public BedRestAsk Last { get; private set; }

        public bool Keeps(SimWorld world, in BedRestAsk ask)
        {
            Asked++;
            Last = ask;
            if (Throws) throw new InvalidOperationException("filter fault");

            return Answer ?? ask.Keeps;
        }
    }

    static SimWorld World(params ITickSystem[] systems) =>
        new(new WorldSettings { Seed = 5, PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 0), systems);

    /// <summary>
    /// A player's animal lying in the bed "bed-1", healthy unless <paramref name="wounded"/>.
    /// </summary>
    static CharacterCold Animal(SimWorld world, bool wounded = false, bool isPlayer = true)
    {
        var cold = new CharacterCold
        {
            Name = "Garru", Race = Human, Stats = new CharacterStats(), Medical = MedicalState.Create(Human, 50), Inventory = new(),
            Fighter = new Fighter(null) { IsAnimal = true }, IsPlayer = isPlayer,
        };
        world.Characters.Spawn(new CharacterHot { Position = Vector3.Zero, Task = (byte)CharacterTask.Idle }, cold, 0);
        if (wounded) cold.Medical.Parts[RLeg].Flesh = cold.Medical.Parts[RLeg].MaxHp * 0.2f;
        cold.InSomething = HeldState.Bed;
        cold.InWhat = "bed-1";
        return cold;
    }

    [Fact]
    public void Without_a_filter_a_healed_animal_gets_up_and_a_wounded_one_stays()
    {
        using var world = World();

        Assert.True(Repertoire.CanLeaveBed(world, Animal(world)));
        Assert.True(Repertoire.StuckInBed(world, Animal(world, wounded: true)));
    }

    [Fact]
    public void A_filter_keeps_a_healed_animal_in_its_bed()
    {
        var rest = new Rest { Answer = true };
        using var world = World(rest);
        var cold = Animal(world);

        Assert.True(Repertoire.StuckInBed(world, cold));
        Assert.Equal(cold.Id, rest.Last.Sleeper);
        Assert.Equal("bed-1", rest.Last.Bed);
        Assert.False(rest.Last.Keeps);
    }

    [Fact]
    public void A_filter_lets_a_wounded_animal_up()
    {
        var rest = new Rest { Answer = false };
        using var world = World(rest);
        var cold = Animal(world, wounded: true);

        Assert.True(Repertoire.CanLeaveBed(world, cold));
        Assert.True(rest.Last.Keeps);
    }

    [Fact]
    public void An_order_gets_a_kept_animal_up_without_asking()
    {
        var rest = new Rest { Answer = true };
        using var world = World(rest);
        var cold = Animal(world);
        cold.OrderQueue.Add(new OrderEntry(TaskType.MoveCusOrdered, new Owner()));

        Assert.True(Repertoire.CanLeaveBed(world, cold));
        Assert.Equal(0, rest.Asked);
    }

    [Fact]
    public void An_animal_the_game_holds_anyway_is_not_asked()
    {
        var rest = new Rest { Answer = false };
        using var world = World(rest);
        var npc = Animal(world, isPlayer: false);
        world.AnimalBedFix = false;
        var own = Animal(world);

        Assert.True(Repertoire.StuckInBed(world, npc));
        Assert.True(Repertoire.StuckInBed(world, own));
        Assert.Equal(0, rest.Asked);
    }

    [Fact]
    public void A_throwing_filter_keeps_the_game_verdict_and_is_not_asked_from_the_next_tick()
    {
        var rest = new Rest { Throws = true };
        using var world = World(rest);
        var cold = Animal(world);

        Assert.True(Repertoire.CanLeaveBed(world, cold));
        world.RunTick();
        int asked = rest.Asked;

        Assert.True(Repertoire.CanLeaveBed(world, cold));
        Assert.Equal(asked, rest.Asked);
    }

    /// <summary>
    /// An order owner that runs anything.
    /// </summary>
    sealed class Owner : IOrderOwner
    {
        public OrderCheck CanRun(SimWorld world, int slot, OrderEntry order) => OrderCheck.Run;

        public void Start(SimWorld world, int slot, OrderEntry order) { }
    }
}
