using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using SimWorld = Meitou.Simulation.World;
using static Meitou.Tests.Bodies.BodyFixtures;

namespace Meitou.Tests.Simulation;

/// <summary>
/// <see cref="CarrySystem.Claimed(SimWorld)"/>, the ground items characters are walking to pick up, as the finder on the workers answers it: the set
/// of a plain scan of the characters' claims, whatever the worker count, after claims start and end.
/// </summary>
public class CarryClaimedTests
{
    /// <summary>
    /// The characters in the table.
    /// </summary>
    const int Size = 5000;

    /// <summary>
    /// The set of the items the living characters are walking to, found by a loop over the slots.
    /// </summary>
    static HashSet<int> PlainScan(CharacterTable table)
    {
        var claimed = new HashSet<int>();
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (table.Next[slot].Alive && table.Cold(slot)?.PickingUpItem is { } item) claimed.Add(item);
        }

        return claimed;
    }

    /// <summary>
    /// A claim now: the character walks to the item.
    /// </summary>
    static void Claim(SimWorld world, int slot, int item) => world.Characters.Cold(slot)!.PickingUpItem = item;

    /// <summary>
    /// The claims of 20 walkers (slots at the edges of a block of 512 among them), two of the walkers going for one item.
    /// </summary>
    static int[] StartClaims(SimWorld world)
    {
        int[] walkers = [0, 1, 511, 512, 513, 1023, 1024, 2047, 3000, 3584, 4095, 4096, Size - 1, 17, 640, 2500, 4300, 4400, 4500, 4800];
        for (int k = 0; k < walkers.Length; k++) Claim(world, walkers[k], 1000 + k / 2 * 10);

        // The last slot's claim is its own, whatever its pair does.
        Claim(world, Size - 1, 9999);

        return walkers;
    }

    /// <summary>
    /// The finder's set equals the plain scan's as claims begin (two walkers on one item among them), as some end, and as a claimer is removed from
    /// the world, with one worker and with several.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void The_claimed_items_equal_a_plain_scan_as_claims_start_and_end(int threads)
    {
        using var world = ScalingCrowd.World(threads);
        for (int slot = 0; slot < Size; slot++) ScalingCrowd.Spawn(world, slot, 0, player: true);
        var table = world.Characters;
        var carry = new CarrySystem(BaseGame, BodyOptions.Default);

        Assert.Empty(carry.Claimed(world));

        int[] walkers = StartClaims(world);

        Assert.Equal(PlainScan(table), carry.Claimed(world));
        Assert.Equal(walkers.Length / 2 + 1, carry.Claimed(world).Count);

        // Some walkers arrive (a shared item stays claimed by the other walker), one more claim starts, and a claimer leaves the world.
        for (int k = 0; k < walkers.Length; k += 3) table.Cold(walkers[k])!.PickingUpItem = null;
        Claim(world, 2, 5000);
        table.Remove(table.IdOf(walkers[19]));

        var claimed = carry.Claimed(world);

        Assert.Equal(PlainScan(table), claimed);
        Assert.Contains(5000, claimed);
        Assert.DoesNotContain(1090, claimed);

        // Everything ends.
        for (int slot = 0; slot < Size; slot++)
        {
            if (table.Cold(slot) is { } cold) cold.PickingUpItem = null;
        }

        Assert.Empty(carry.Claimed(world));
    }
}
