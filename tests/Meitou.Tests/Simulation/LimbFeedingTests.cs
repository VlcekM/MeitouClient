using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Animals eat severed limbs (<see cref="Meitou.Simulation.World.AnimalsEatLimbs"/>, a Meitou choice; docs/game/character-stats.md "Eating"): 259's
/// finder offers a hungry player animal a limb on the ground when no food lies near, and the pick-up of it by an animal without a <c>mouth</c> point
/// eats it where it lies; off, the game's finder takes only food and such an animal leaves the limb.
/// </summary>
public class LimbFeedingTests
{
    /// <summary>
    /// Where the rig's animal stands (open ground, away from the rig's other characters and items).
    /// </summary>
    static readonly Vector3 At = new(400, 300, 400);

    /// <summary>
    /// The rig with a hungry animal (stomach empty, hunger 2) of the player's faction or another at <see cref="At"/>.
    /// </summary>
    static (TaskStartTests.Rig Rig, CharacterId Animal) Setup(bool player = true)
    {
        var rig = new TaskStartTests.Rig(carrying: false, decide: true);
        var animal = rig.Add(At.X, At.Z, player);
        var cold = rig.Cold(animal);
        cold.Medical!.SetAnimalBody(1, 1);
        (cold.Medical.Hunger, cold.Medical.Fed) = (2, 0);
        return (rig, animal);
    }

    /// <summary>
    /// Drops a severed limb (<c>item function</c> 17) <paramref name="away"/> from the animal; its ground id.
    /// </summary>
    static int DropLimb(TaskStartTests.Rig rig, float away) =>
        Drop(rig, new ItemInstance { Record = "limb-t", ItemFunction = FeedSystem.LimbFunction, Quantity = 1 }, away);

    /// <summary>
    /// Drops raw meat (<c>item function</c> 15) <paramref name="away"/> from the animal; its ground id.
    /// </summary>
    static int DropMeat(TaskStartTests.Rig rig, float away) =>
        Drop(rig, new ItemInstance { Record = "meat-t", ItemFunction = FeedSystem.RawFoodFunction, Quantity = 1, Charges = 60, MaxCharges = 60 }, away);

    /// <summary>
    /// Drops <paramref name="item"/> <paramref name="away"/> from the animal; its ground id.
    /// </summary>
    static int Drop(TaskStartTests.Rig rig, ItemInstance item, float away)
    {
        rig.World.GroundItems.Drop(item, At + new Vector3(away, 0, 0), 0);
        return rig.World.GroundItems.All[^1].Id;
    }

    /// <summary>
    /// What 259's finder gives <paramref name="who"/> on the ground.
    /// </summary>
    static GroundItem? Pick(TaskStartTests.Rig rig, CharacterId who) => FeedSystem.GroundFood(rig.World, rig.Data, who.Slot, rig.Cold(who));

    [Fact]
    public void A_hungry_player_animal_is_sent_to_a_limb_when_no_food_lies_near()
    {
        var (rig, animal) = Setup();
        using var _ = rig;
        int limb = DropLimb(rig, 50);

        Assert.Equal(limb, Pick(rig, animal)?.Id);
    }

    [Fact]
    public void Faithful_the_finder_takes_no_limb()
    {
        var (rig, animal) = Setup();
        using var _ = rig;
        rig.World.AnimalsEatLimbs = false;
        DropLimb(rig, 50);

        Assert.Null(Pick(rig, animal));
    }

    [Fact]
    public void Food_comes_before_a_nearer_limb()
    {
        var (rig, animal) = Setup();
        using var _ = rig;
        DropLimb(rig, 10);
        int meat = DropMeat(rig, 60);

        Assert.Equal(meat, Pick(rig, animal)?.Id);
    }

    [Fact]
    public void A_limb_out_of_reach_is_not_taken()
    {
        var (rig, animal) = Setup();
        using var _ = rig;
        DropLimb(rig, FeedSystem.FoodOnGroundRange + 5);

        Assert.Null(Pick(rig, animal));
    }

    [Fact]
    public void Wild_animals_and_people_take_no_limb()
    {
        var (rig, wild) = Setup(player: false);
        using var _ = rig;
        DropLimb(rig, 50);
        var person = rig.Add(At.X, At.Z, player: true);
        (rig.Cold(person).Medical!.Hunger, rig.Cold(person).Medical!.Fed) = (2, 0);

        Assert.Null(Pick(rig, wild));
        Assert.Null(Pick(rig, person));
    }

    [Fact]
    public void Feed_animals_off_takes_no_limb()
    {
        var (rig, animal) = Setup();
        using var _ = rig;
        DropLimb(rig, 50);
        rig.World.Player.SquadAi &= ~SquadAi.Feed;

        Assert.Null(Pick(rig, animal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_mouthless_animal_eats_the_limb_it_fetched_where_it_lies(bool eatsLimbs)
    {
        var (rig, animal) = Setup();
        using var _ = rig;
        rig.World.AnimalsEatLimbs = eatsLimbs;
        int limb = DropLimb(rig, 5);
        var cold = rig.Cold(animal);
        (cold.PickingUpItem, cold.FetchingFood) = (limb, true);

        PickUps.PickUpWorkers(rig.World, null);

        Assert.Equal(!eatsLimbs, rig.World.GroundItems.Find(limb) is not null);
        Assert.Equal(eatsLimbs ? 0.3f : 0, cold.Medical!.Fed, 3);
        Assert.Null(cold.Mouth);
    }
}
